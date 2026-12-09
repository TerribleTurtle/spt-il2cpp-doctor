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
}
