using System.Globalization;
using Microsoft.CodeAnalysis;
using SptIl2CppDoctor.Analyzers.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Analyzers.Tests;

public sealed class SubtleFootgunAnalyzersTests
{
    private const string SyntheticWave4DInteropSource = """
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

        public class CompositeDisposable : Il2CppSystem.Object
        {
            private static readonly IntPtr NativeMethodInfoPtr_AddDisposable = new IntPtr(1);
            public CompositeDisposable(IntPtr ptr) : base(ptr) { }
            public CompositeDisposable() : base(IntPtr.Zero) { }

            public void AddDisposable(Il2CppSystem.Action destroy) { _ = NativeMethodInfoPtr_AddDisposable; }
            public T AddDisposable<T>(T disposable) => disposable;

            [OverloadResolutionPriority(-1)]
            public void AddDisposable(System.Action destroy) { }
        }

        namespace Bsg.GameSettings
        {
            public class BaseSettingsController<T> : Il2CppSystem.Object
            {
                private static readonly IntPtr NativeMethodInfoPtr_Stub = new IntPtr(1);
                public BaseSettingsController(IntPtr ptr) : base(ptr) { }
                public void AddDisposable(Il2CppSystem.Action action) { _ = NativeMethodInfoPtr_Stub; }
            }
        }

        public static class BSGGameSettingsArgumentExtensions
        {
            public static void AddDisposable<T>(this Bsg.GameSettings.BaseSettingsController<T> self, System.Action action) { }
        }

        public static class AssemblyCSharpArgumentExtensions
        {
            public static void AddDisposable(this EFT.UI.UIElement self, System.Action action) { }
        }

        namespace EFT
        {
            public struct BlittableVector
            {
                public float X;
                public float Y;
            }

            public sealed class MongoID : Il2CppSystem.ValueType
            {
                private static readonly IntPtr NativeFieldInfoPtr__counter = new IntPtr(1);
                public MongoID(IntPtr ptr) : base(ptr) { }
                public MongoID(uint timeStamp, ulong counter, string stringId) : base(IntPtr.Zero) { }

                public uint _timeStamp { get; set; }
                public ulong _counter { get; set; }
                public string? _stringID { get; set; }

                public static MongoID Generate(bool isClient = true) => new MongoID(IntPtr.Zero);
                public MongoID Clone() => new MongoID(IntPtr.Zero);
            }

            public class Item : Il2CppSystem.Object
            {
                private static readonly IntPtr NativeFieldInfoPtr_TemplateId = new IntPtr(1);
                public Item(IntPtr ptr) : base(ptr) { }
                public MongoID TemplateId { get => new MongoID(IntPtr.Zero); set { } }
            }
        }

        namespace EFT.UI
        {
            public class UIElement : UnityEngine.MonoBehaviour
            {
                private static readonly IntPtr NativeMethodInfoPtr_AddDisposable = new IntPtr(1);
                public UIElement(IntPtr ptr) : base(ptr) { }
                public void AddDisposable(Il2CppSystem.Action action) { _ = NativeMethodInfoPtr_AddDisposable; }
            }

            public class UIInputNode : UnityEngine.MonoBehaviour
            {
                private static readonly IntPtr NativeFieldInfoPtr_UI = new IntPtr(1);
                public UIInputNode(IntPtr ptr) : base(ptr) { }
                public CompositeDisposable UI => new CompositeDisposable(IntPtr.Zero);
                public T AddDisposable<T>(T disposable) => disposable;
                public void AddDisposable(Il2CppSystem.Action destroy) { }
            }
        }

        namespace EFT.Communications
        {
            public class Notification : Il2CppSystem.Object
            {
                private static readonly IntPtr NativeMethodInfoPtr_Ctor = new IntPtr(1);
                public Notification(IntPtr ptr) : base(ptr) { }
                public Notification() : base(IntPtr.Zero) { _ = NativeMethodInfoPtr_Ctor; }
                public virtual string Description => string.Empty;
            }
        }

        namespace EFT.InventoryLogic
        {
            public class ItemTemplate : Il2CppSystem.Object
            {
                private static readonly IntPtr NativeMethodInfoPtr_Ctor = new IntPtr(1);
                public ItemTemplate(IntPtr ptr) : base(ptr) { }
                public ItemTemplate() : base(IntPtr.Zero) { _ = NativeMethodInfoPtr_Ctor; }
            }
        }

        namespace EFT.InventoryLogic.Operations
        {
            public class BaseInventoryCommand : Il2CppSystem.Object
            {
                private static readonly IntPtr NativeMethodInfoPtr_Ctor = new IntPtr(1);
                public BaseInventoryCommand(IntPtr ptr) : base(ptr) { }
                public BaseInventoryCommand() : base(IntPtr.Zero) { _ = NativeMethodInfoPtr_Ctor; }
            }

            public class CommandWithOwner : BaseInventoryCommand
            {
                public CommandWithOwner(IntPtr ptr) : base(ptr) { }
                public CommandWithOwner() : base(IntPtr.Zero) { }
            }
        }

        namespace EFT.Quests
        {
            public class Condition : Il2CppSystem.Object
            {
                private static readonly IntPtr NativeMethodInfoPtr_Ctor = new IntPtr(1);
                public Condition(IntPtr ptr) : base(ptr) { }
                public Condition() : base(IntPtr.Zero) { _ = NativeMethodInfoPtr_Ctor; }
                public virtual string FormattedDescription => string.Empty;
            }

            public class ConditionZone : Condition
            {
                public ConditionZone(IntPtr ptr) : base(ptr) { }
                public ConditionZone() : base(IntPtr.Zero) { }
            }
        }

        namespace EFT.Hideout
        {
            public class Requirement : Il2CppSystem.Object
            {
                private static readonly IntPtr NativeMethodInfoPtr_Ctor = new IntPtr(1);
                public Requirement(IntPtr ptr) : base(ptr) { }
                public Requirement() : base(IntPtr.Zero) { _ = NativeMethodInfoPtr_Ctor; }
            }
        }

        namespace Unity.Collections
        {
            public sealed class NativeArray<T> : Il2CppSystem.ValueType where T : struct
            {
                private static readonly IntPtr NativeMethodInfoPtr_Stub = new IntPtr(1);
                public NativeArray(IntPtr ptr) : base(ptr) { }
                public int Length => 4;
                public T this[int index]
                {
                    get => default;
                    set { _ = NativeMethodInfoPtr_Stub; }
                }
            }

            public sealed class NativeSlice<T> : Il2CppSystem.ValueType where T : struct
            {
                private static readonly IntPtr NativeMethodInfoPtr_Stub = new IntPtr(1);
                public NativeSlice(IntPtr ptr) : base(ptr) { }
                public T this[int index]
                {
                    get => default;
                    set { _ = NativeMethodInfoPtr_Stub; }
                }
            }
        }

        namespace Il2CppSystem
        {
            public sealed class ArraySegment<T> : Il2CppSystem.ValueType
            {
                public ArraySegment(IntPtr ptr) : base(ptr) { }
                public int Offset { get; set; }
            }

            public sealed class Span<T> : Il2CppSystem.ValueType
            {
                public Span(IntPtr ptr) : base(ptr) { }
                public T this[int index] { get => default!; set { } }
            }

            public sealed class Memory<T> : Il2CppSystem.ValueType
            {
                public Memory(IntPtr ptr) : base(ptr) { }
                public int Length { get; set; }
            }
        }

        namespace EFT.Dialogs
        {
            public class DialogAction : Il2CppSystem.Object
            {
                private static readonly IntPtr NativeMethodInfoPtr_Ctor = new IntPtr(1);
                public DialogAction(IntPtr ptr) : base(ptr) { }
                public DialogAction() : base(IntPtr.Zero) { _ = NativeMethodInfoPtr_Ctor; }
            }
        }
        """;

    private static readonly Lazy<PortableExecutableReference> SyntheticWave4DInteropReference =
        new(() => AnalyzerTestHarness.CompileInteropStubReference("Assembly-CSharp", SyntheticWave4DInteropSource));

    [Fact]
    public async Task SelfGate_WithoutBepInExIl2CppReference_EmitsZeroDiagnostics()
    {
        const string source = """
            using System;
            using EFT;
            using EFT.InventoryLogic.Operations;
            using EFT.UI;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            public sealed class UnportedPayload : CommandWithOwner
            {
                public UnportedPayload(IntPtr ptr) : base(ptr) { }
                public string Action = "SendToPlayer";
            }

            public static class UnportedHelpers
            {
                public static void Leak(UIInputNode node, Action cb, MongoID id)
                {
                    node.UI.AddDisposable(cb);
                    var copy = id;
                    copy._counter = 1;
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: false,
            extraReferences: [SyntheticWave4DInteropReference.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [
                new AddDisposableAnalyzer(),
                new Il2CppValueTypeMutationAnalyzer(),
                new NativeJsonModelAnalyzer(),
            ]);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Sptil014_GenericAddDisposableBindingManagedDelegates_ReportsWarning()
    {
        const string source = """
            using System;
            using EFT.UI;

            namespace SampleMod;

            public delegate void CustomCleanupDelegate();

            public static class LeakyUiScreen
            {
                public static void BindBad(UIInputNode node, Action onClose, CustomCleanupDelegate custom)
                {
                    // 1. CompositeDisposable.AddDisposable<Action>(Action) beats [OverloadResolutionPriority(-1)] AddDisposable(Action)
                    node.UI.AddDisposable(onClose);

                    // 2. Explicit new Action(...) binds generic AddDisposable<Action>
                    node.UI.AddDisposable(new Action(Cleanup));

                    // 3. Inline C# 10+ lambda infers natural type System.Action and ALSO binds CompositeDisposable.AddDisposable<Action>
                    node.UI.AddDisposable(() => Cleanup());

                    // 4. Direct UIInputNode.AddDisposable<T> binding custom CLR delegate
                    node.AddDisposable(custom);
                }

                private static void Cleanup() { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticWave4DInteropReference.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new AddDisposableAnalyzer()]);

        Assert.Equal(4, diagnostics.Length);
        Assert.All(diagnostics, static d =>
        {
            Assert.Equal("SPTIL014", d.Id);
            Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
            Assert.Contains("Il2CppSystem.Action", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task Sptil014_Il2CppActionCast_DirectLambda_RealDisposable_AndExtensionAdapters_ProduceZeroDiagnostics()
    {
        const string source = """
            using System;
            using Bsg.GameSettings;
            using EFT.UI;

            namespace SampleMod;

            public sealed class ManagedDisposer
            {
                public T AddDisposable<T>(T item) => item;
            }

            public static class CleanUiScreen
            {
                public static void BindClean(
                    UIInputNode node,
                    UIElement element,
                    Action onClose,
                    Il2CppSystem.IDisposable il2cppDisposable,
                    BaseSettingsController<Action> settingsController,
                    ManagedDisposer managedDisposer)
                {
                    // 1. Explicit cast / typed Il2CppSystem.Action binds non-generic AddDisposable(Il2CppSystem.Action)
                    node.UI.AddDisposable((Il2CppSystem.Action)onClose);
                    node.UI.AddDisposable((Il2CppSystem.Action)(() => Cleanup()));
                    Il2CppSystem.Action release = new Action(Cleanup);
                    node.UI.AddDisposable(release);

                    // 2. UIElement has single-overload extension AssemblyCSharpArgumentExtensions.AddDisposable(this UIElement, Action)
                    element.AddDisposable(() => Cleanup());
                    element.AddDisposable(onClose);

                    // 3. Valid IL2CPP IDisposable object passed to AddDisposable<T>(T)
                    node.UI.AddDisposable(il2cppDisposable);

                    // 4. PassSptArgumentExtensions generic extension method taking System.Action directly (even when class T is Action!)
                    settingsController.AddDisposable(onClose);

                    // 5. Pure managed non-IL2CPP helper class
                    managedDisposer.AddDisposable(onClose);
                }

                private static void Cleanup() { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticWave4DInteropReference.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new AddDisposableAnalyzer()]);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Sptil015_UnclonedNonBlittableStructWrapperCopiesMutatedInMethod_ReportWarnings()
    {
        const string source = """
            using System;
            using System.Collections.Generic;
            using EFT;

            namespace SampleMod;

            public sealed class ManagedHolder
            {
                public MongoID CurrentId { get; set; } = MongoID.Generate();
            }

            public sealed class OuterContainer
            {
                public ManagedHolder Holder = new ManagedHolder();
            }

            public sealed class BoxAliasingBugs
            {
                private MongoID _fieldId = MongoID.Generate();

                public void ParameterCopyMutated(MongoID src)
                {
                    var copy = src;
                    copy._counter = 42;
                }

                public void LocalToLocalCopyIncremented()
                {
                    var first = new MongoID(1, 2, "abc");
                    var second = first;
                    second._counter++;
                }

                public void ManagedCollectionAndPropertyCopiesMutated(List<MongoID> list, ManagedHolder holder)
                {
                    var fromList = list[0];
                    fromList._timeStamp = 10;

                    var fromProp = holder.CurrentId;
                    fromProp._stringID = "mutated";
                }

                public void FieldCopyMutatedInSameMethod(MongoID incoming)
                {
                    _fieldId = incoming;
                    _fieldId._counter += 5;
                }

                public MongoID SnapshotBackupCorruptedByMutatingOriginal(MongoID src)
                {
                    var backup = src;
                    src._counter = 99;
                    return backup;
                }

                public void PartialBranchCloneStillAliasesOnElsePath(MongoID src, bool shouldClone)
                {
                    var copy = src;
                    if (shouldClone)
                    {
                        copy = copy.Clone();
                    }

                    copy._counter = 7;
                }

                public void TernaryWithUnclonedArmAliases(MongoID src, bool flag)
                {
                    var copy = flag ? src : src.Clone();
                    copy._counter = 8;
                }

                public void LoopBackEdgeIntroducesUnclonedAlias(MongoID src)
                {
                    var cur = src.Clone();
                    for (var i = 0; i < 2; i++)
                    {
                        cur._counter++;
                        cur = src;
                    }
                }

                public Action CapturedAliasMutatedInsideLambda(MongoID src)
                {
                    var copy = src;
                    return () => copy._counter = 123;
                }

                public ulong LazyBufferCopiedThenComparedAgainstOriginalStillWarns()
                {
                    _fieldId ??= new MongoID(1, 2, "buf");
                    var copy = _fieldId;
                    copy._counter = 55;
                    return _fieldId._counter;
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticWave4DInteropReference.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppValueTypeMutationAnalyzer()]);

        Assert.Equal(11, diagnostics.Length);
        Assert.All(diagnostics, static d =>
        {
            Assert.Equal("SPTIL015", d.Id);
            Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
            Assert.Contains(".Clone()", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task Sptil015_ClonedCopies_ReadOnlyAliases_FreshBoxes_Nullable_AndIl2CppEnum_ProduceZeroDiagnostics()
    {
        const string source = """
            using System;
            using EFT;
            using Il2CppInterop.Runtime.InteropTypes.Arrays;

            namespace SampleMod;

            public sealed class CleanValueTypeFlows
            {
                public static void ValidPatterns(
                    MongoID src,
                    MongoID? maybeNull,
                    Item item,
                    Il2CppReferenceArray<MongoID> il2cppArray,
                    Il2CppSystem.Nullable<int> il2cppNullable,
                    Il2CppSystem.Enum il2cppEnum,
                    BlittableVector blittableVec,
                    bool flag)
                {
                    // 1. Direct .Clone() copy
                    var cloned = src.Clone();
                    cloned._counter = 1;

                    // 2. Null-conditional + coalescing .Clone()
                    var coalesced = maybeNull?.Clone() ?? src.Clone();
                    coalesced._counter = 2;

                    // 3. Reassigned to .Clone() before mutation
                    var initiallyAliased = src;
                    _ = initiallyAliased._counter;
                    initiallyAliased = initiallyAliased.Clone();
                    initiallyAliased._counter = 3;

                    // 4. Both branches of if/else assign fresh boxes (or guard returns early)
                    var branched = src;
                    if (flag)
                    {
                        branched = src.Clone();
                    }
                    else
                    {
                        branched = new MongoID(1, 2, "fresh");
                    }
                    branched._counter = 4;

                    var guarded = src;
                    if (!flag)
                    {
                        return;
                    }
                    else
                    {
                        guarded = guarded.Clone();
                    }
                    guarded._counter = 5;

                    // 5. Read-only alias and reference rebinding without box mutation
                    var readOnlyCopy = src;
                    _ = readOnlyCopy._timeStamp;
                    readOnlyCopy = MongoID.Generate();
                    readOnlyCopy._counter = 6;

                    // 6. Fresh boxes from IL2CPP native wrapper property & Il2CppReferenceArray<T> indexer (call il2cpp_value_box)
                    var fromNativeProp = item.TemplateId;
                    fromNativeProp._counter = 7;

                    var fromIl2CppArr = il2cppArray[0];
                    fromIl2CppArr._counter = 8;

                    // 7. Il2CppSystem.Nullable<T>, Il2CppSystem.Enum (upstream Il2CppInterop 1.6.15 ref type), and plain blittable struct
                    var nullableCopy = il2cppNullable;
                    nullableCopy.Value = 10;

                    var enumCopy = il2cppEnum;
                    enumCopy.HasFlag = true;

                    var vecCopy = blittableVec;
                    vecCopy.X = 3f;
                }

                public static void IntentionalInPlaceMutatorWithoutCopy(MongoID target)
                {
                    target._counter = 100;
                }

                private MongoID? _pooledPacketData;

                public void IntentionalLazyPooledBufferShorthandInDeserialize(ulong nextCounter)
                {
                    _pooledPacketData ??= new MongoID(0, 0, "pool");
                    var data = _pooledPacketData;
                    data._counter = nextCounter;
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticWave4DInteropReference.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppValueTypeMutationAnalyzer()]);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Sptil015_BL20_SharedBufferHandles_AndStrictStraightLineCopyMutateWriteBack_ProduceZeroDiagnostics()
    {
        const string source = """
            using System.Collections.Generic;
            using EFT;
            using Unity.Collections;

            namespace SampleMod;

            public sealed class ManagedHolder
            {
                public MongoID CurrentId { get; set; } = MongoID.Generate();
                public int Version { get; set; }
            }

            public sealed class SainStylePlayerData
            {
                private MongoID _cachedSlot = MongoID.Generate();
                public NativeArray<BlittableVector> RaycastCommands { get; set; } = null!;
                public NativeArray<BlittableVector> RaycastHits { get; set; } = null!;

                // 1. Exact SAIN PlayerData.ScheduleRaycasts pattern + shared buffer handles without writeback
                public void ScheduleRaycastsAndMutateBufferHandles(
                    NativeSlice<BlittableVector> slice,
                    Il2CppSystem.ArraySegment<int> segment,
                    Il2CppSystem.Span<int> span,
                    Il2CppSystem.Memory<int> memory)
                {
                    var commands = RaycastCommands;
                    var hits = RaycastHits;
                    for (var i = 0; i < commands.Length; i++)
                    {
                        commands[i] = new BlittableVector { X = i, Y = 1f };
                        hits[i] = default;
                    }
                    RaycastCommands = commands;
                    RaycastHits = hits;

                    var sliceCopy = slice;
                    sliceCopy[0] = default;

                    var segCopy = segment;
                    segCopy.Offset = 2;

                    var spanCopy = span;
                    spanCopy[0] = 9;

                    var memCopy = memory;
                    memCopy.Length = 4;
                }

                // 2. Straight-line CS1612 copy-mutate-writeback on managed property, indexer, array slot, and unaliased field
                public void StraightLineCopyMutateWriteBack(ManagedHolder holder, List<MongoID> list, MongoID[] arr, int idx)
                {
                    var propCopy = holder.CurrentId;
                    propCopy._counter = 10;
                    propCopy._timeStamp = (uint)holder.Version;
                    holder.CurrentId = propCopy;

                    var secondPropCopy = holder.CurrentId;
                    secondPropCopy._counter = 11;
                    holder.CurrentId = secondPropCopy;

                    var listCopy = list[idx];
                    listCopy._counter += 1;
                    _ = list.Count;
                    list[idx] = listCopy;

                    var arrCopy = arr[0];
                    arrCopy._stringID = "updated";
                    arr[0] = arrCopy;

                    var fieldCopy = _cachedSlot;
                    fieldCopy._counter = 77;
                    _cachedSlot = fieldCopy;
                }

                // 3. Straight-line copy-mutate-writeback inside a loop body
                public void StraightLineInsideLoop(ManagedHolder holder)
                {
                    for (var k = 0; k < 3; k++)
                    {
                        var id = holder.CurrentId;
                        id._counter = (ulong)k;
                        holder.CurrentId = id;
                    }
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticWave4DInteropReference.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppValueTypeMutationAnalyzer()]);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Sptil015_BL20_Guardrails_InterveningRead_EarlyExit_IndexShift_ReceiverEscape_PostWriteBackMutation_AndValueParam_StillWarn()
    {
        const string source = """
            using System;
            using System.Collections.Generic;
            using EFT;

            namespace SampleMod;

            public sealed class ManagedHolder
            {
                public MongoID CurrentId { get; set; } = MongoID.Generate();
            }

            public sealed class OuterContainer
            {
                public ManagedHolder Holder = new ManagedHolder();
            }

            public static class UnsafeWriteBackPatterns
            {
                // 1. Intervening read of the source property before write-back observes mutated shared box early
                public static ulong InterveningReadBeforeWriteBack(ManagedHolder holder)
                {
                    var x = holder.CurrentId;
                    x._counter = 10;
                    var seenBeforeWriteBack = holder.CurrentId._counter;
                    holder.CurrentId = x;
                    return seenBeforeWriteBack;
                }

                // 2. Conditional early return after mutation before write-back leaves source mutated on early-exit path
                public static void EarlyReturnBeforeWriteBack(ManagedHolder holder, bool abort)
                {
                    var x = holder.CurrentId;
                    x._counter = 20;
                    if (abort)
                    {
                        return;
                    }

                    holder.CurrentId = x;
                }

                // 3. Conditional throw after mutation before write-back
                public static void EarlyThrowBeforeWriteBack(ManagedHolder holder, bool bad)
                {
                    var x = holder.CurrentId;
                    x._counter = 30;
                    if (bad)
                    {
                        throw new InvalidOperationException("aborted");
                    }

                    holder.CurrentId = x;
                }

                // 4. Outer loop break after mutation before write-back
                public static void OuterLoopBreakBeforeWriteBack(ManagedHolder holder, bool stop)
                {
                    for (var i = 0; i < 2; i++)
                    {
                        var x = holder.CurrentId;
                        x._counter = 40;
                        if (stop)
                        {
                            break;
                        }

                        holder.CurrentId = x;
                    }
                }

                // 5. Index local modified between read and write-back writes to a different slot!
                public static void MutatedIndexBetweenReadAndWriteBack(List<MongoID> list, int i)
                {
                    var x = list[i];
                    x._counter = 50;
                    i++;
                    list[i] = x;
                }

                // 6. Receiver escapes to external method call before write-back (may read half-mutated holder.CurrentId)
                public static void ReceiverEscapesToMethodBeforeWriteBack(ManagedHolder holder)
                {
                    var x = holder.CurrentId;
                    x._counter = 60;
                    Observe(holder);
                    holder.CurrentId = x;
                }

                // 7. Post-writeback mutation of local copy still mutates holder.CurrentId in IL2CPP (unlike Mono struct)
                public static void PostWriteBackMutationStillWarns(ManagedHolder holder)
                {
                    var x = holder.CurrentId;
                    x._counter = 70;
                    holder.CurrentId = x;
                    x._counter = 71;
                }

                // 8. By-value parameter write-back still mutates caller's heap box in IL2CPP (unlike Mono by-value struct param)
                public static void ByValueParameterWriteBackStillWarns(MongoID incoming)
                {
                    var x = incoming;
                    x._counter = 80;
                    incoming = x;
                }

                // 9. Ref parameter copy-mutate-writeback still mutates caller's shared native heap box in-place without .Clone()
                public static void RefParameterWriteBackStillWarns(ref MongoID incoming)
                {
                    var x = incoming;
                    x._counter = 90;
                    incoming = x;
                }

                // 10. Pre-existing live alias of field corrupted by subsequent copy-mutate-writeback on that field
                private static MongoID _sharedField = MongoID.Generate();
                public static MongoID PreAliasedFieldBeforeWriteBackStillWarns()
                {
                    var saved = _sharedField;
                    var x = _sharedField;
                    x._counter = 100;
                    _sharedField = x;
                    return saved;
                }

                // 11. Pre-existing live alias of property corrupted by subsequent copy-mutate-writeback on that property
                public static MongoID PreAliasedPropertyBeforeWriteBackStillWarns(ManagedHolder holder)
                {
                    var saved = holder.CurrentId;
                    var x = holder.CurrentId;
                    x._counter = 110;
                    holder.CurrentId = x;
                    return saved;
                }

                // 12. Residual local from first write-back read after second write-back observes mutated shared box
                public static ulong SequentialWriteBackReadingFirstResidualLocalStillWarns(ManagedHolder holder)
                {
                    var first = holder.CurrentId;
                    first._counter = 1;
                    holder.CurrentId = first;

                    var second = holder.CurrentId;
                    second._counter = 2;
                    holder.CurrentId = second;

                    return first._counter;
                }

                // 13. Outer local assigned via write-back inside a child 'if' block and read after a subsequent outer write-back
                public static ulong CrossBlockResidualAliasReadAfterSecondWriteBackStillWarns(ManagedHolder holder, bool initFirst)
                {
                    MongoID first = default!;
                    if (initFirst)
                    {
                        first = holder.CurrentId;
                        first._counter = 1;
                        holder.CurrentId = first;
                    }

                    var crossBlockSecond = holder.CurrentId;
                    crossBlockSecond._counter = 2;
                    holder.CurrentId = crossBlockSecond;
                    return first._counter;
                }

                // 14. Outer loop-carried residual alias read at top of loop before being reassigned in a child block
                public static ulong LoopCarriedOuterResidualAliasReadOnNextIterationStillWarns(ManagedHolder holder, bool flag)
                {
                    MongoID prev = default!;
                    ulong observed = 0;
                    for (var k = 0; k < 2; k++)
                    {
                        if (k == 1)
                        {
                            observed = prev._counter;
                        }

                        var loopCarriedCur = holder.CurrentId;
                        loopCarriedCur._counter = (ulong)(k + 1);
                        holder.CurrentId = loopCarriedCur;

                        if (flag)
                        {
                            prev = holder.CurrentId;
                            prev._counter += 10;
                            holder.CurrentId = prev;
                        }
                    }

                    return observed;
                }

                // 15. Residual alias declared directly in a for-loop initializer carries across iterations
                public static ulong ForInitializerResidualAliasCarriesAcrossIterationsStillWarns(ManagedHolder holder)
                {
                    var k = 0;
                    ulong seen = 0;
                    for (MongoID forInitPrev = default!; k < 2; k++)
                    {
                        if (k == 1)
                        {
                            seen = forInitPrev._counter;
                        }

                        if (k == 0)
                        {
                            forInitPrev = holder.CurrentId;
                            forInitPrev._counter = 10;
                            holder.CurrentId = forInitPrev;
                        }

                        var forInitCur = holder.CurrentId;
                        forInitCur._counter = 999;
                        holder.CurrentId = forInitCur;
                    }

                    return seen;
                }

                // 16. Chained field receiver escaping to external method before write-back may observe half-mutated property
                public static void ChainedFieldReceiverEscapeBeforeWriteBackStillWarns(OuterContainer outer)
                {
                    var chainedFieldCopy = outer.Holder.CurrentId;
                    chainedFieldCopy._counter = 60;
                    Observe(outer.Holder);
                    outer.Holder.CurrentId = chainedFieldCopy;
                }

                private static void Observe(ManagedHolder h) { _ = h.CurrentId; }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticWave4DInteropReference.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppValueTypeMutationAnalyzer()]);

        Assert.All(diagnostics, static d => Assert.Equal("SPTIL015", d.Id));
        var reportedMethods = diagnostics
            .Select(static d => d.Location.SourceTree?.GetRoot().FindToken(d.Location.SourceSpan.Start).Parent?.AncestorsAndSelf()
                .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>()
                .FirstOrDefault()?.Identifier.ValueText)
            .Where(static name => !string.IsNullOrEmpty(name))
            .ToHashSet(StringComparer.Ordinal);

        string[] expectedUnsafeMethods =
        [
            "InterveningReadBeforeWriteBack",
            "EarlyReturnBeforeWriteBack",
            "EarlyThrowBeforeWriteBack",
            "OuterLoopBreakBeforeWriteBack",
            "MutatedIndexBetweenReadAndWriteBack",
            "ReceiverEscapesToMethodBeforeWriteBack",
            "PostWriteBackMutationStillWarns",
            "ByValueParameterWriteBackStillWarns",
            "RefParameterWriteBackStillWarns",
            "PreAliasedFieldBeforeWriteBackStillWarns",
            "PreAliasedPropertyBeforeWriteBackStillWarns",
            "SequentialWriteBackReadingFirstResidualLocalStillWarns",
            "CrossBlockResidualAliasReadAfterSecondWriteBackStillWarns",
            "LoopCarriedOuterResidualAliasReadOnNextIterationStillWarns",
            "ForInitializerResidualAliasCarriesAcrossIterationsStillWarns",
            "ChainedFieldReceiverEscapeBeforeWriteBackStillWarns",
        ];

        foreach (var methodName in expectedUnsafeMethods)
        {
            Assert.Contains(methodName, reportedMethods);
        }

        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("'crossBlockSecond'", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("'loopCarriedCur'", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("'forInitCur'", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("'chainedFieldCopy'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sptil015_BL27_RefLocalSkip_PreBreakLoopAlias_AndSwitchExpressionFlow()
    {
        const string source = """
            using System;
            using System.Collections.Generic;
            using EFT;

            namespace SampleMod;

            public static class Bl27FlowPrecisionCases
            {
                // --- ZERO-FP CLEAN CASES ---

                public static void RefLocalInPlaceMutationClean(MongoID[] arr)
                {
                    ref var x = ref arr[0];
                    x._counter++;

                    ref var rebound = ref arr[0];
                    rebound = ref arr[1];
                    rebound._counter += 2;
                }

                public static void GuardBreakSkipsFallthroughMutationClean(MongoID src, List<MongoID> list, bool stop)
                {
                    for (var i = 0; i < list.Count; i++)
                    {
                        var copy = src;
                        if (stop)
                        {
                            break;
                        }
                        else
                        {
                            copy = copy.Clone();
                        }

                        copy._counter = 1;
                    }
                }

                public static void BreakAliasDoesNotPolluteLoopBackEdgeClean(List<MongoID> list, bool done)
                {
                    var x = new MongoID(1, 2, "fresh");
                    for (var i = 0; i < list.Count; i++)
                    {
                        x._counter = (ulong)i;
                        if (done)
                        {
                            x = list[i];
                            break;
                        }
                    }
                }

                public static void SwitchExpressionAllFreshOrThrowClean(MongoID src, int mode)
                {
                    var cleanSwitch = mode switch
                    {
                        0 => src.Clone(),
                        1 => new MongoID(1, 2, "fresh"),
                        _ => throw new InvalidOperationException(),
                    };

                    cleanSwitch._counter = 3;
                }

                // --- TRUE-POSITIVE CASES (must each report SPTIL015) ---

                public static void ValueCopyFromRefLocalStillWarns(MongoID[] arr)
                {
                    ref var r = ref arr[0];
                    var copyFromRef = r;
                    copyFromRef._counter++;
                }

                public static void PreBreakForLoopAliasSurvivesToPostLoopMutation(List<MongoID> list, bool match)
                {
                    var forBreakFound = new MongoID(1, 2, "fresh");
                    for (var i = 0; i < list.Count; i++)
                    {
                        if (match)
                        {
                            forBreakFound = list[i];
                            break;
                        }
                    }

                    forBreakFound._counter = 10;
                }

                public static void PreBreakForEachLoopAliasSurvivesToPostLoopMutation(List<MongoID> list, bool match)
                {
                    var forEachBreakFound = new MongoID(1, 2, "fresh");
                    foreach (var item in list)
                    {
                        if (match)
                        {
                            forEachBreakFound = item;
                            break;
                        }
                    }

                    forEachBreakFound._counter = 20;
                }

                public static void PreBreakWhileLoopAliasSurvivesToPostLoopMutation(List<MongoID> list, bool match)
                {
                    var whileBreakFound = new MongoID(1, 2, "fresh");
                    var i = 0;
                    while (i < list.Count)
                    {
                        if (match)
                        {
                            whileBreakFound = list[i];
                            break;
                        }

                        i++;
                    }

                    whileBreakFound._counter = 30;
                }

                public static void PreContinueLoopAliasSurvivesToNextIteration(List<MongoID> list, bool take)
                {
                    var continueCarried = new MongoID(1, 2, "fresh");
                    for (var i = 0; i < list.Count; i++)
                    {
                        if (i > 0)
                        {
                            continueCarried._counter = 40;
                        }

                        if (take)
                        {
                            continueCarried = list[i];
                            continue;
                        }
                    }
                }

                public static void SwitchExpressionAliasedArmPropagates(MongoID src, int mode)
                {
                    var switchArmCopy = mode switch
                    {
                        0 => src.Clone(),
                        1 => src,
                        _ => new MongoID(1, 2, "fresh"),
                    };

                    switchArmCopy._counter = 50;
                }

                public static void SwitchExpressionSideEffectingArmPreservesAlias(MongoID src, int mode)
                {
                    var switchEffectCopy = new MongoID(1, 2, "fresh");
                    _ = mode switch
                    {
                        0 => (switchEffectCopy = src)._counter,
                        _ => (switchEffectCopy = new MongoID(1, 2, "other"))._counter,
                    };

                    switchEffectCopy._counter = 60;
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticWave4DInteropReference.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppValueTypeMutationAnalyzer()]);

        Assert.All(diagnostics, static d => Assert.Equal("SPTIL015", d.Id));
        Assert.DoesNotContain(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("'x'", StringComparison.Ordinal));
        Assert.DoesNotContain(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("'rebound'", StringComparison.Ordinal));
        Assert.DoesNotContain(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("'copy'", StringComparison.Ordinal));
        Assert.DoesNotContain(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("'cleanSwitch'", StringComparison.Ordinal));

        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("'copyFromRef'", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("'forBreakFound'", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("'forEachBreakFound'", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("'whileBreakFound'", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("'continueCarried'", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("'switchArmCopy'", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("'switchEffectCopy'", StringComparison.Ordinal));
        Assert.Equal(7, diagnostics.Length);
    }

    [Fact]
    public async Task Sptil016_DifferentialFikaSendItemsPayload_f34715a2ParentReportsWarnings_AndFixedCommitIsClean()
    {
        // Exact Fika-Plugin f34715a2~1 SendItemsPayload : CommandWithOwner before fix
        const string beforeF34715a2Source = """
            using System;
            using System.Text.Json.Serialization;
            using EFT.InventoryLogic.Operations;
            using Il2CppInterop.Runtime.Injection;

            namespace Fika.Core.UI.Patches;

            public sealed class SendItemsPayload : CommandWithOwner
            {
                public SendItemsPayload(IntPtr pointer) : base(pointer)
                {
                }

                public SendItemsPayload() : base(ClassInjector.DerivedConstructorPointer<SendItemsPayload>())
                {
                    ClassInjector.DerivedConstructorBody(this);
                    ClassInjector.InvokeBaseConstructor<CommandWithOwner>(this);
                }

                [JsonPropertyName("Action")]
                public string Action = "SendToPlayer";

                [JsonPropertyName("itemIds")]
                public string[] ItemIds = Array.Empty<string>();

                [JsonPropertyName("target")]
                public string Target = string.Empty;
            }
            """;

        // Exact Fika-Plugin f34715a2 SendItemsPayload : CommandWithOwner after fix
        const string afterF34715a2Source = """
            using System;
            using EFT.InventoryLogic.Operations;
            using Il2CppInterop.Runtime.Injection;
            using Il2CppInterop.Runtime.InteropTypes.Arrays;
            using Il2CppInterop.Runtime.InteropTypes.Fields;

            namespace Fika.Core.UI.Patches;

            public sealed class SendItemsPayload : CommandWithOwner
            {
                public Il2CppStringField Action = null!;
                public Il2CppReferenceField<Il2CppStringArray> itemIds = null!;
                public Il2CppStringField target = null!;

                public SendItemsPayload(IntPtr pointer) : base(pointer)
                {
                }

                public SendItemsPayload(string[] ids, string receiver) : base(ClassInjector.DerivedConstructorPointer<SendItemsPayload>())
                {
                    ClassInjector.DerivedConstructorBody(this);
                    ClassInjector.InvokeBaseConstructor<CommandWithOwner>(this);
                    Action.Set("SendToPlayer");
                    itemIds.Set(new Il2CppStringArray(ids));
                    target.Set(receiver);
                }
            }
            """;

        var beforeCompilation = AnalyzerTestHarness.CreateModCompilation(
            beforeF34715a2Source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticWave4DInteropReference.Value]);

        var beforeDiagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            beforeCompilation,
            [new NativeJsonModelAnalyzer()]);

        Assert.Equal(3, beforeDiagnostics.Length);
        Assert.All(beforeDiagnostics, static d =>
        {
            Assert.Equal("SPTIL016", d.Id);
            Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
        });
        Assert.Contains(beforeDiagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("SendItemsPayload.Action", StringComparison.Ordinal));
        Assert.Contains(beforeDiagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("SendItemsPayload.ItemIds", StringComparison.Ordinal));
        Assert.Contains(beforeDiagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("SendItemsPayload.Target", StringComparison.Ordinal));

        var afterCompilation = AnalyzerTestHarness.CreateModCompilation(
            afterF34715a2Source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticWave4DInteropReference.Value]);

        var afterDiagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            afterCompilation,
            [new NativeJsonModelAnalyzer()]);

        Assert.Empty(afterDiagnostics);
    }

    [Fact]
    public async Task Sptil016_NativeNewtonsoftHierarchiesCatchPlainFieldsAndAutoProps_WhileCleanModelsAndNotificationsPass()
    {
        const string source = """
            using System;
            using System.Text.Json.Serialization;
            using EFT.Communications;
            using EFT.Dialogs;
            using EFT.Hideout;
            using EFT.InventoryLogic;
            using EFT.Quests;
            using Il2CppInterop.Runtime.Attributes;
            using Il2CppInterop.Runtime.Injection;
            using Il2CppInterop.Runtime.InteropTypes.Fields;

            namespace SampleMod;

            // Positive 1: ConditionZone subclass with plain auto-property and [JsonPropertyName] private field
            public sealed class BrokenCustomCondition : ConditionZone
            {
                public BrokenCustomCondition(IntPtr ptr) : base(ptr) { }
                public float PlantTime { get; set; }

                [JsonPropertyName("zoneId")]
                private string _zoneId = string.Empty;
            }

            // Positive 2: ItemTemplate, Hideout Requirement, and DialogAction subclasses with plain public fields/auto-props
            public sealed class BrokenCustomTemplate : ItemTemplate
            {
                public BrokenCustomTemplate(IntPtr ptr) : base(ptr) { }
                public int CustomSlots;
            }

            public sealed class BrokenCustomRequirement : Requirement
            {
                public BrokenCustomRequirement(IntPtr ptr) : base(ptr) { }
                public string RequiredItemId { get; init; } = string.Empty;
            }

            public sealed class BrokenDialogAction : DialogAction
            {
                public BrokenDialogAction(IntPtr ptr) : base(ptr) { }
                public bool ForceTrigger;
            }

            // Negative 1: WTT-CommonLib ConditionSalvage pattern (Il2Cpp*Field + computed override property + private unattributed cache + ignored props)
            public sealed class CleanConditionSalvage : ConditionZone
            {
                public const string KindKey = "ConditionSalvage";
                public static int RegisteredCount;

                public Il2CppValueField<float> plantTime = null!;
                public Il2CppStringField zoneId = null!;

                private bool _cachedEvaluation;

                [NonSerialized]
                public int TransientTick;

                [JsonIgnore]
                public string TransientNote { get; set; } = string.Empty;

                [HideFromIl2Cpp]
                public string ManagedOnlyLabel { get; set; } = string.Empty;

                public CleanConditionSalvage(IntPtr ptr) : base(ptr) { }

                public override string FormattedDescription => $"{zoneId.Value}:{plantTime.Value}:{_cachedEvaluation}";
            }

            // Negative 2: EFT.Communications.Notification subclass deserialized via mod's own managed System.Text.Json WebSocket
            public sealed class CleanManagedWebSocketNotification : Notification
            {
                public CleanManagedWebSocketNotification(IntPtr ptr) : base(ptr) { }

                [JsonPropertyName("nickname")]
                public string Nickname = string.Empty;

                public override string Description => Nickname;
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticWave4DInteropReference.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new NativeJsonModelAnalyzer()]);

        Assert.Equal(5, diagnostics.Length);
        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BrokenCustomCondition.PlantTime", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BrokenCustomCondition._zoneId", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BrokenCustomTemplate.CustomSlots", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BrokenCustomRequirement.RequiredItemId", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BrokenDialogAction.ForceTrigger", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sptil015_BL122_DirectMemberWritesOnFreshBoxIl2CppReceivers_ReportWarningsAndAvoidFalsePositives()
    {
        const string extraStub = """
            using System;
            using Il2CppInterop.Runtime.InteropTypes;
            using Il2CppInterop.Runtime.InteropTypes.Arrays;

            namespace EFT
            {
                public sealed class LightState : Il2CppSystem.ValueType
                {
                    public LightState(IntPtr ptr) : base(ptr) { }
                    public bool IsActive { get; set; }
                    public int Mode { get; set; }
                    public Player? Owner { get; set; }
                    public Il2CppStructArray<int>? Flags { get; set; }
                }

                public class Player : Il2CppSystem.Object
                {
                    public Player(IntPtr ptr) : base(ptr) { }
                    public float Health { get; set; }
                }

                public class TacticalComboVisualController : UnityEngine.MonoBehaviour
                {
                    public TacticalComboVisualController(IntPtr ptr) : base(ptr) { }
                    public Il2CppReferenceArray<LightState> LightStates => new Il2CppReferenceArray<LightState>(1);
                    public LightState ActiveState { get => new LightState(IntPtr.Zero); set { } }
                    public LightState GetCurrentState() => new LightState(IntPtr.Zero);
                    public Il2CppSystem.Collections.Generic.List<LightState> StateList => new Il2CppSystem.Collections.Generic.List<LightState>(IntPtr.Zero);
                }
            }
            """;

        var extraRef = AnalyzerTestHarness.CompileInteropStubReference("TacticalStubs", extraStub);

        const string source = """
            using System;
            using System.Collections.Generic;
            using EFT;
            using Il2CppInterop.Runtime.InteropTypes.Arrays;

            namespace SampleMod;

            public sealed class ManagedHolder
            {
                public LightState CachedState { get; set; } = new LightState(IntPtr.Zero);
                public LightState GetCachedState() => CachedState;
            }

            public sealed class FreshBoxWriteProbe
            {
                public static void BadDirectWrites(
                    TacticalComboVisualController ctrl,
                    Il2CppReferenceArray<LightState> states,
                    int i)
                {
                    // 1. Direct write on Il2CppReferenceArray<T>[i] indexer receiver (BetterTacticalDevicesHandling pattern)
                    states[i].IsActive = true;

                    // 2. Compound assignment on IL2CPP property receiver
                    ctrl.ActiveState.Mode += 1;

                    // 3. Increment on IL2CPP List<T>[i] indexer receiver
                    ctrl.StateList[i].Mode++;

                    // 4. Direct write on IL2CPP method-call receiver
                    ctrl.GetCurrentState().IsActive = false;

                    // 5. Direct write via chained property + indexer
                    ctrl.LightStates[0].Mode = 2;

                    // 6. Direct write inside a for loop must emit exactly 1 diagnostic (no 2-pass duplicate)
                    for (var idx = 0; idx < states.Length; idx++)
                    {
                        states[idx].IsActive = true;
                    }
                }

                public static void SafePatterns(
                    TacticalComboVisualController ctrl,
                    Il2CppReferenceArray<LightState> states,
                    Il2CppSystem.Object boxedState,
                    LightState[] managedArray,
                    List<LightState> managedList,
                    ManagedHolder managedHolder,
                    int i)
                {
                    // Safe 1: Copy into local, mutate, write back
                    var state = states[i];
                    state.IsActive = true;
                    states[i] = state;

                    // Safe 2: Write to a heap reference-type class accessed THROUGH a fresh-box struct field
                    states[i].Owner!.Health = 100f;

                    // Safe 3: Cast<T>() wraps an existing native pointer in-place rather than allocating a throwaway fresh box
                    boxedState.Cast<LightState>().IsActive = true;

                    // Safe 4: Write to a heap IL2CPP array accessed THROUGH a fresh-box struct field
                    _ = states[i].Flags;

                    // Safe 5: Plain managed CLR array, managed List<T>, and managed holder properties/methods (no fresh il2cpp_value_box)
                    managedArray[i].IsActive = true;
                    managedList[i].IsActive = true;
                    managedHolder.CachedState.IsActive = true;
                    managedHolder.GetCachedState().IsActive = true;

                    // Safe 6: Object initializer on new LightState
                    var created = new LightState(IntPtr.Zero) { IsActive = true };
                    _ = created;
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SyntheticWave4DInteropReference.Value, extraRef]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppValueTypeMutationAnalyzer()]);

        var sptil015 = diagnostics.Where(static d => d.Id == "SPTIL015").ToArray();
        Assert.Equal(6, sptil015.Length);
        Assert.All(sptil015, static d =>
        {
            Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
            Assert.Contains("temporary native box", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        });
    }
}
