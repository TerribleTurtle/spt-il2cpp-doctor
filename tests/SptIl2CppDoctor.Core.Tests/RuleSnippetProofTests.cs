using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using SptIl2CppDoctor.Analyzers;
using SptIl2CppDoctor.Core.Analysis;
using SptIl2CppDoctor.Core.Models;
using SptIl2CppDoctor.Core.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Core.Tests;

/// <summary>
/// Automated proof tests verifying that RuleCatalog BeforeSnippet triggers its rule
/// and AfterSnippet clears it across Roslyn (SPTIL001-SPTIL030) and manifest/project rules.
/// </summary>
public sealed class RuleSnippetProofTests
{
    private static readonly Lazy<IReadOnlyList<MetadataReference>> CoreBclReferences = new(() =>
    {
        var trusted = (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string) ?? string.Empty;
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "System.Runtime.dll",
            "System.Private.CoreLib.dll",
            "System.Collections.dll",
            "System.Linq.dll",
            "System.Reflection.dll",
            "System.Text.Json.dll",
            "netstandard.dll",
        };

        return trusted
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(p => wanted.Contains(Path.GetFileName(p)))
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToArray();
    });

    private static readonly Lazy<IReadOnlyList<MetadataReference>> SnippetStubReferences = new(() =>
    {
        var bepCore = CompileRef(
            "BepInEx.Core",
            """
            using System;
            using System.Collections.Generic;
            namespace BepInEx.Logging { public sealed class ManualLogSource { public void LogInfo(object data) { } } }
            namespace BepInEx.Bootstrap
            {
                public abstract class BaseChainloader<T> { public Dictionary<string, PluginInfo> Plugins { get; } = new(); }
            }
            namespace BepInEx
            {
                public sealed class PluginInfo { public BepInPlugin Metadata { get; } = new("id", "n", "1.0.0"); public object? Instance { get; } }
                [AttributeUsage(AttributeTargets.Class)]
                public sealed class BepInPlugin : Attribute
                {
                    public BepInPlugin(string g, string n, string v) { Version = v; }
                    public string Version { get; }
                }
                [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
                public sealed class BepInDependency : Attribute
                {
                    public BepInDependency(string guid, string version) { }
                }
            }
            """);

        var bepIl2Cpp = CompileRef(
            "BepInEx.Unity.IL2CPP",
            """
            using BepInEx.Bootstrap;
            using BepInEx.Logging;
            namespace BepInEx.Unity.IL2CPP
            {
                public abstract class BasePlugin
                {
                    public ManualLogSource Log { get; } = new();
                    public abstract void Load();
                    public T AddComponent<T>() => default!;
                }
                public sealed class IL2CPPChainloader : BaseChainloader<BasePlugin>
                {
                    public static IL2CPPChainloader Instance { get; } = new();
                }
            }
            """,
            bepCore);

        var bepMono = CompileRef(
            "BepInEx",
            """
            using System.Collections.Generic;
            using BepInEx.Logging;
            namespace BepInEx
            {
                public abstract class BaseUnityPlugin { protected ManualLogSource Logger { get; } = new(); }
            }
            namespace BepInEx.Bootstrap
            {
                public static class Chainloader { public static Dictionary<string, PluginInfo> PluginInfos { get; } = new(); }
            }
            """,
            bepCore);

        var il2CppRt = CompileRef(
            "Il2CppInterop.Runtime",
            """
            using System;
            using System.Collections.Generic;
            [assembly: System.Reflection.AssemblyVersion("1.6.29.0")]
            namespace Il2CppInterop.Common.Attributes
            {
                [AttributeUsage(AttributeTargets.All, Inherited = false)]
                public sealed class OriginalNameAttribute : Attribute
                {
                    public OriginalNameAttribute(string asm, string ns, string name) { }
                }

                [AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor)]
                public sealed class InlinedIntoAttribute : Attribute
                {
                    public InlinedIntoAttribute(string[] callers, int count, int directCalls, string? forwardsTo) { }
                }
            }
            namespace Il2CppInterop.Runtime.InteropTypes
            {
                public interface IIl2CppObjectBase { IntPtr Pointer { get; } }
                public class Il2CppObjectBase : IIl2CppObjectBase
                {
                    public Il2CppObjectBase(IntPtr p) { }
                    public IntPtr Pointer => IntPtr.Zero;
                    public T? TryCast<T>() where T : class => default;
                    public T Cast<T>() where T : class => default!;
                }
            }
            namespace Il2CppInterop.Runtime.InteropTypes.Arrays
            {
                using Il2CppInterop.Runtime.InteropTypes;
                public abstract class Il2CppArrayBase<T> : Il2CppObjectBase
                {
                    protected Il2CppArrayBase(IntPtr p) : base(p) { }
                    public virtual T this[int i] { get => default!; set { } }
                }
                public sealed class Il2CppStructArray<T> : Il2CppArrayBase<T> where T : unmanaged
                {
                    public Il2CppStructArray(IntPtr p) : base(p) { }
                    public Il2CppStructArray(long size) : base(IntPtr.Zero) { }
                    public static implicit operator Il2CppStructArray<T>(T[] arr) => new(IntPtr.Zero);
                }
                public sealed class Il2CppReferenceArray<T> : Il2CppArrayBase<T>
                {
                    public Il2CppReferenceArray(IntPtr p) : base(p) { }
                    public Il2CppReferenceArray(long size) : base(IntPtr.Zero) { }
                }
                public sealed class Il2CppStringArray : Il2CppArrayBase<string>
                {
                    public Il2CppStringArray(IntPtr p) : base(p) { }
                }
            }
            namespace Il2CppInterop.Runtime.InteropTypes.Fields
            {
                public class Il2CppStringField { public string? Value { get; set; } }
            }
            namespace Il2CppInterop.Runtime.Attributes
            {
                [AttributeUsage(AttributeTargets.Method | AttributeTargets.Property)]
                public sealed class HideFromIl2CppAttribute : Attribute { }
            }
            namespace Il2CppInterop.Runtime.Injection
            {
                using Il2CppInterop.Runtime.InteropTypes;
                public static class ClassInjector
                {
                    public static IntPtr DerivedConstructorPointer<T>() => IntPtr.Zero;
                    public static void DerivedConstructorBody(Il2CppObjectBase o) { }
                    public static void InvokeBaseConstructor(Il2CppObjectBase o, params object?[] args) { }
                    public static void RegisterTypeInIl2Cpp<T>(RegisterTypeOptions? options = null) where T : class { }
                }
                public sealed class Il2CppInterfaceCollection
                {
                    public Il2CppInterfaceCollection(IEnumerable<Type> interfaces) { }
                }
                public sealed class RegisterTypeOptions { public Il2CppInterfaceCollection? Interfaces { get; init; } }
            }
            namespace Il2CppSystem
            {
                using Il2CppInterop.Runtime.InteropTypes;
                public class Object : Il2CppObjectBase { public Object(IntPtr p) : base(p) { } }
                public class ValueType : Object { public ValueType(IntPtr p) : base(p) { } }
                public class Action : Object
                {
                    public Action(IntPtr p) : base(p) { }
                    public static implicit operator Action(System.Action a) => new(IntPtr.Zero);
                }
            }
            namespace Il2CppSystem.Collections
            {
                using Il2CppInterop.Runtime.InteropTypes;
                public interface IEnumerator : IIl2CppObjectBase { }
            }
            namespace Il2CppSystem.Collections.Generic
            {
                public class List<T> : Il2CppSystem.Object { public List(IntPtr p) : base(p) { } }
            }
            namespace Il2CppSystem.Runtime.CompilerServices
            {
                public readonly struct TaskAwaiter : System.Runtime.CompilerServices.INotifyCompletion
                {
                    public bool IsCompleted => true;
                    public void OnCompleted(System.Action c) { }
                    public void GetResult() { }
                }
            }
            namespace Il2CppSystem.Threading.Tasks
            {
                public class Task : Il2CppSystem.Object
                {
                    public Task(IntPtr p) : base(p) { }
                    public Il2CppSystem.Runtime.CompilerServices.TaskAwaiter GetAwaiter() => default;
                }
            }
            """);

        var unity = CompileRef(
            "UnityEngine.CoreModule",
            """
            using System;
            using System.Runtime.CompilerServices;
            using Il2CppInterop.Runtime.InteropTypes;
            using Il2CppInterop.Runtime.InteropTypes.Arrays;
            namespace UnityEngine
            {
                public struct Vector3 { public float x, y, z; }
                public class Object : Il2CppObjectBase { public Object(IntPtr p) : base(p) { } }
                public class Component : Object { public Component(IntPtr p) : base(p) { } }
                public class Behaviour : Component { public Behaviour(IntPtr p) : base(p) { } }
                public class MonoBehaviour : Behaviour
                {
                    private static readonly IntPtr NativeMethodInfoPtr_StartCoroutine = new IntPtr(1);
                    public MonoBehaviour(IntPtr p) : base(p) => _ = NativeMethodInfoPtr_StartCoroutine;
                    public object StartCoroutine(Il2CppSystem.Collections.IEnumerator routine) => null!;
                    [OverloadResolutionPriority(-1)]
                    public object StartCoroutine(System.Collections.IEnumerator routine) => null!;
                }
                public class RectTransform : Component
                {
                    public RectTransform(IntPtr p) : base(p) { }
                    public void GetWorldCorners(Il2CppStructArray<Vector3> fourCornersArray) { }
                }
            }
            namespace UnityEngine.EventSystems
            {
                public interface IEventSystemHandler : IIl2CppObjectBase { }
                public interface IPointerClickHandler : IEventSystemHandler { }
            }
            """,
            il2CppRt);

        var harmony = CompileRef(
            "0Harmony",
            """
            using System;
            using System.Collections.Generic;
            using System.Reflection;
            namespace HarmonyLib
            {
                public sealed class CodeInstruction { }
                public static class AccessTools
                {
                    public static MethodInfo? Method(Type t, string name, Type[]? parameters = null) => null;
                    public static MethodInfo? PropertyGetter(Type t, string name) => null;
                    public static PropertyInfo? Property(Type t, string name) => null;
                    public static FieldInfo? Field(Type t, string name) => null;
                    public static ConstructorInfo? Constructor(Type t, Type[]? parameters = null) => null;
                    public static List<ConstructorInfo> GetDeclaredConstructors(Type t, bool? searchForStatic = null) => new();
                }
            }
            """);

        var sptModules = CompileRef(
            "SPTushonka.Modules",
            """
            using System;
            using System.Reflection;
            using BepInEx.Logging;
            namespace SPTushonka.Reflection.Patching
            {
                public abstract class ModulePatch { protected abstract MethodBase GetTargetMethod(); }
                [AttributeUsage(AttributeTargets.Method)] public sealed class PatchPrefixAttribute : Attribute { }
                [AttributeUsage(AttributeTargets.Method)] public sealed class PatchPostfixAttribute : Attribute { }
                [AttributeUsage(AttributeTargets.Method)] public sealed class PatchFinalizerAttribute : Attribute { }
                [AttributeUsage(AttributeTargets.Method)] public sealed class PatchTranspilerAttribute : Attribute { }
            }
            namespace SPTushonka.Reflection.Il2Cpp
            {
                public static class Il2CppInjection { public static void RegisterAll(Assembly asm, ManualLogSource log) { } }
                public static class MainThread
                {
                    public static Il2CppThreadScope AttachToIl2Cpp() => default;
                    public readonly struct Il2CppThreadScope : IDisposable { public void Dispose() { } }
                }
                public static class Il2CppTaskExtensions
                {
                    public static System.Threading.Tasks.Task AsManaged(this Il2CppSystem.Threading.Tasks.Task task) => System.Threading.Tasks.Task.CompletedTask;
                }
            }
            """,
            bepCore, il2CppRt);

        var eft = CompileRef(
            "Assembly-CSharp",
            """
            using System;
            using Il2CppInterop.Common.Attributes;
            using Il2CppInterop.Runtime.InteropTypes;
            using Il2CppInterop.Runtime.InteropTypes.Arrays;
            namespace EFT
            {
                [OriginalName("Assembly-CSharp.dll", "EFT", "EItemInfoButton")]
                public enum EItemInfoButton { Inspect = 0 }
                public interface IItemOwner : IIl2CppObjectBase { }
                public class Item : Il2CppSystem.Object { public Item(IntPtr p) : base(p) { } }
                public class MongoID : Il2CppSystem.ValueType
                {
                    public MongoID(IntPtr p) : base(p) { }
                    public ulong _counter { get; set; }
                    public MongoID Clone() => new(IntPtr.Zero);
                }
                public class StateBox : Il2CppSystem.ValueType
                {
                    public StateBox(IntPtr p) : base(p) { }
                    public bool IsActive { get; set; }
                }
                public class BotControllerSettings : Il2CppSystem.ValueType
                {
                    private static readonly IntPtr NativeClassPtr = new IntPtr(10);
                    public BotControllerSettings(IntPtr p) : base(p) { }
                    public BotControllerSettings() : base(IntPtr.Zero) { }
                }
                public interface IBasePriceSource : IIl2CppObjectBase { }
                public class WorldInteractiveObject : Il2CppSystem.Object
                {
                    private static readonly IntPtr NativeMethodInfoPtr_PlaySound = new IntPtr(11);
                    public WorldInteractiveObject(IntPtr p) : base(p) => _ = NativeMethodInfoPtr_PlaySound;
                    public virtual void PlaySound() { }
                }
                public class LootableContainer : WorldInteractiveObject
                {
                    private static readonly IntPtr NativeClassPtr = new IntPtr(12);
                    public LootableContainer(IntPtr p) : base(p) { }
                }
                public class Minefield : Il2CppSystem.Object
                {
                    private static readonly IntPtr NativeMethodInfoPtr_Fire = new IntPtr(13);
                    public Minefield(IntPtr p) : base(p) => _ = NativeMethodInfoPtr_Fire;
                    public Il2CppSystem.Collections.IEnumerator FireCoroutine() => null!;
                }
                public class Player : UnityEngine.MonoBehaviour
                {
                    private static readonly IntPtr NativeMethodInfoPtr_Act = new IntPtr(1);
                    private static readonly IntPtr NativeFieldInfoPtr_health = new IntPtr(2);
                    private static readonly IntPtr NativeFieldInfoPtr_BotSettings = new IntPtr(3);
                    public Player(IntPtr p) : base(p) => _ = NativeMethodInfoPtr_Act;
                    public Player(int id) : base(IntPtr.Zero) => _ = id;
                    public float health { get; set; }
                    public BotControllerSettings BotSettings { get => new(); set { _ = NativeFieldInfoPtr_BotSettings; _ = value; } }
                    public void Act(Il2CppSystem.Collections.Generic.List<Item> items) => _ = (items, NativeMethodInfoPtr_Act);
                }
                public class AbstractGame : Il2CppSystem.Object
                {
                    public AbstractGame(IntPtr p) : base(p) { }
                    public bool InRaid { [InlinedInto(new[] { "EFT.Skill.get_IsInRaid()" }, 5, 0, null)] get => true; }
                }
                public class Skill : Il2CppSystem.Object
                {
                    private static readonly IntPtr NativeMethodInfoPtr_get_IsInRaid = new IntPtr(1);
                    public Skill(IntPtr p) : base(p) => _ = NativeMethodInfoPtr_get_IsInRaid;
                    public bool IsInRaid => true;
                }
                public class PoolManager : Il2CppSystem.Object
                {
                    public PoolManager(IntPtr p) : base(p) { }
                    public T CreateFromPool<T>() => default!;
                }
                public class LocalGame : Il2CppSystem.Object
                {
                    private static readonly IntPtr NativeMethodInfoPtr_SpawnPlayer = new IntPtr(1);
                    public LocalGame(IntPtr p) : base(p) => _ = NativeMethodInfoPtr_SpawnPlayer;
                    public void SpawnPlayer() { }
                }
                public class NativeController : Il2CppSystem.Object
                {
                    public NativeController(IntPtr p) : base(p) { }
                    public NativeController() : base(IntPtr.Zero) { }
                }
                public class CompositeDisposable : Il2CppSystem.Object
                {
                    public CompositeDisposable(IntPtr p) : base(p) { }
                    public void AddDisposable(Il2CppSystem.Action a) { }
                    public T AddDisposable<T>(T d) => d;
                }
                public class EquipmentTab : UnityEngine.MonoBehaviour
                {
                    private static readonly IntPtr NativeFieldInfoPtr__slotViews = new IntPtr(1);
                    public EquipmentTab(IntPtr p) : base(p) => _ = NativeFieldInfoPtr__slotViews;
                    public object? _slotViews { get; set; }
                }
                public class InventoryController : Il2CppSystem.Object
                {
                    private static readonly IntPtr NativeMethodInfoPtr_Apply = new IntPtr(1);
                    public InventoryController(IntPtr p) : base(p) => _ = NativeMethodInfoPtr_Apply;
                    public void Apply(Il2CppSystem.Collections.Generic.List<Item> items, Il2CppStringArray names) { }
                    public Il2CppSystem.Threading.Tasks.Task TryRunNetworkTransaction(object op) => new(IntPtr.Zero);
                }
                public class ContextInteractions<T> : Il2CppSystem.Object
                {
                    private static readonly IntPtr NativeMethodInfoPtr_Run = new IntPtr(1);
                    public ContextInteractions(IntPtr p) : base(p) => _ = NativeMethodInfoPtr_Run;
                }
                public static class JsonExtensions
                {
                    public static string ToJson(object obj) => "{}";
                }
            }
            namespace EFT.Quests
            {
                public class Condition : Il2CppSystem.Object
                {
                    public Condition(IntPtr p) : base(p) { }
                }
            }
            """,
            il2CppRt, unity);

        return [.. CoreBclReferences.Value, bepCore, bepIl2Cpp, bepMono, il2CppRt, unity, harmony, sptModules, eft];
    });

    private static PortableExecutableReference CompileRef(string asmName, string source, params MetadataReference[] extraRefs)
    {
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview));
        var refs = new List<MetadataReference>(CoreBclReferences.Value);
        refs.AddRange(extraRefs);
        var comp = CSharpCompilation.Create(
            asmName,
            [tree],
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var ms = new MemoryStream();
        var res = comp.Emit(ms);
        if (!res.Success)
        {
            var errs = string.Join("\n", res.Diagnostics.Where(static d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error));
            throw new InvalidOperationException($"Failed to emit snippet stub '{asmName}':\n{errs}");
        }

        return MetadataReference.CreateFromImage(ms.ToArray());
    }

    private static ImmutableArray<DiagnosticAnalyzer> AllRoslynAnalyzers =>
    [
        new PluginLifecycleAnalyzer(),
        new BepInDependencyAnalyzer(),
        new HarmonyPatchSafetyAnalyzer(),
        new ClassInjectionAnalyzer(),
        new Il2CppTypeBoundaryAnalyzer(),
        new AddDisposableAnalyzer(),
        new Il2CppValueTypeMutationAnalyzer(),
        new NativeJsonModelAnalyzer(),
        new ManagedJsonOnIl2CppAnalyzer(),
        new Il2CppThreadScopeAnalyzer(),
        new Il2CppFieldReflectionAnalyzer(),
        new Il2CppTaskAwaitAnalyzer(),
        new Il2CppInterfaceRegistrationAnalyzer(),
        new Il2CppGenericCustomEnumAnalyzer(),
        new Il2CppOutBufferArrayAnalyzer(),
        new Il2CppConditionalWeakTableAnalyzer(),
        new Il2CppReflectionTypeArrayAnalyzer(),
        new Il2CppInterfaceEqualityAnalyzer(),
        new Il2CppNullValueTypeSetterAnalyzer(),
        new PlainClassImplementsIl2CppInterfaceAnalyzer(),
        new Il2CppManagedLockAnalyzer(),
        new Il2CppConstructorLookupAnalyzer(),
    ];

    [Fact]
    public void All53Rules_HaveNonEmptyDistinctBeforeAndAfterSnippets()
    {
        Assert.Equal(53, RuleCatalog.All.Count);
        foreach (var rule in RuleCatalog.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(rule.BeforeSnippet), $"{rule.Id} missing BeforeSnippet");
            Assert.False(string.IsNullOrWhiteSpace(rule.AfterSnippet), $"{rule.Id} missing AfterSnippet");
            Assert.NotEqual(rule.BeforeSnippet, rule.AfterSnippet);
        }
    }

    [Theory]
    [InlineData(RuleIds.Sptil001BaseUnityPluginOnIl2Cpp)]
    [InlineData(RuleIds.Sptil002StrandedUnityMessageOnBasePlugin)]
    [InlineData(RuleIds.Sptil003BepInDependencyRangeOrLegacyGuid)]
    [InlineData(RuleIds.Sptil004RemovedPatchKind)]
    [InlineData(RuleIds.Sptil005TripleUnderscoreField)]
    [InlineData(RuleIds.Sptil006PatchSignatureMismatch)]
    [InlineData(RuleIds.Sptil007SyntheticOrFieldAccessorTarget)]
    [InlineData(RuleIds.Sptil008InlinedTarget)]
    [InlineData(RuleIds.Sptil009GenericSharedBody)]
    [InlineData(RuleIds.Sptil010MissingIntPtrConstructor)]
    [InlineData(RuleIds.Sptil011MissingInvokeBaseConstructor)]
    [InlineData(RuleIds.Sptil012UnsupportedIl2CppExportSignature)]
    [InlineData(RuleIds.Sptil013InvalidIl2CppCastOrPattern)]
    [InlineData(RuleIds.Sptil014AddDisposableDelegateBinding)]
    [InlineData(RuleIds.Sptil015UnclonedValueTypeMutation)]
    [InlineData(RuleIds.Sptil016NativeJsonPlainField)]
    [InlineData(RuleIds.Sptil017NonPointerBaseConstructor)]
    [InlineData(RuleIds.Sptil018ManagedJsonOnIl2Cpp)]
    [InlineData(RuleIds.Sptil019UndisposedIl2CppThreadScope)]
    [InlineData(RuleIds.Sptil020MissingDerivedConstructorBody)]
    [InlineData(RuleIds.Sptil021ClrFieldReflectionOnIl2CppWrapper)]
    [InlineData(RuleIds.Sptil022LegacyChainloaderApi)]
    [InlineData(RuleIds.Sptil023BareAwaitOnIl2CppTask)]
    [InlineData(RuleIds.Sptil024IncompleteIl2CppInterfaceRegistration)]
    [InlineData(RuleIds.Sptil025CustomEnumInIl2CppGeneric)]
    [InlineData(RuleIds.Sptil026ManagedArrayOutBuffer)]
    [InlineData(RuleIds.Sptil027ConditionalWeakTableOnIl2Cpp)]
    [InlineData(RuleIds.Sptil028ClrTypeInIl2CppReflectionSignature)]
    [InlineData(RuleIds.Sptil029InterfaceReferenceEquality)]
    [InlineData(RuleIds.Sptil030GenericManagedIl2CppSubclass)]
    [InlineData(RuleIds.Sptil031NullValueTypeSetter)]
    [InlineData(RuleIds.Sptil032PlainClassImplementsIl2CppInterface)]
    [InlineData(RuleIds.Sptil033ManagedLockOnIl2CppWrapper)]
    [InlineData(RuleIds.Sptil034UnfilteredIl2CppConstructorLookup)]
    [InlineData(RuleIds.Sptil035InheritedPatchReflectedType)]
    [InlineData(RuleIds.Sptil037CoroutinePrefixSkipWithoutResult)]
    public async Task RoslynRuleCatalogSnippets_BeforeTriggersRule_AndAfterClearsRule(string ruleId)
    {
        Assert.True(RuleCatalog.TryGet(ruleId, out var descriptor));
        var beforeSource = WrapRoslynSnippet(ruleId, descriptor.BeforeSnippet!, isAfter: false);
        var afterSource = WrapRoslynSnippet(ruleId, descriptor.AfterSnippet!, isAfter: true);

        var beforeDiags = await RunRoslynAnalyzersAsync(beforeSource);
        var afterDiags = await RunRoslynAnalyzersAsync(afterSource);

        Assert.Contains(beforeDiags, d => string.Equals(d.Id, ruleId, StringComparison.Ordinal));
        Assert.DoesNotContain(afterDiags, d => string.Equals(d.Id, ruleId, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(RuleIds.TargetFrameworkMismatch)]
    [InlineData(RuleIds.NuGetSourceMapping)]
    [InlineData(RuleIds.ServerPackageTrap)]
    [InlineData(RuleIds.PrePatchVersionGate)]
    [InlineData(RuleIds.LegacySptGuid)]
    [InlineData(RuleIds.LegacySptDataPath)]
    [InlineData(RuleIds.InteropAssemblyShadow)]
    [InlineData(RuleIds.LegacyFramework)]
    public void ManifestRuleCatalogSnippets_BeforeTriggersRule_AndAfterClearsRule(string ruleId)
    {
        Assert.True(RuleCatalog.TryGet(ruleId, out var descriptor));
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_snippet_proof_{ruleId}_{Guid.NewGuid():N}");
        try
        {
            var beforeDir = Path.Combine(tempRoot, "before");
            var afterDir = Path.Combine(tempRoot, "after");
            Directory.CreateDirectory(beforeDir);
            Directory.CreateDirectory(afterDir);

            var beforeCsproj = MaterializeManifestSnippetProject(ruleId, beforeDir, descriptor.BeforeSnippet!);
            var afterCsproj = MaterializeManifestSnippetProject(ruleId, afterDir, descriptor.AfterSnippet!);

            var beforeReport = ProjectHealthAnalyzer.Analyze(beforeCsproj);
            var afterReport = ProjectHealthAnalyzer.Analyze(afterCsproj);

            Assert.Contains(beforeReport.Diagnostics, d => string.Equals(d.RuleId, ruleId, StringComparison.Ordinal));
            Assert.DoesNotContain(afterReport.Diagnostics, d => string.Equals(d.RuleId, ruleId, StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    private static async Task<ImmutableArray<Diagnostic>> RunRoslynAnalyzersAsync(string source)
    {
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview));
        var compilation = CSharpCompilation.Create(
            "RuleSnippetProof",
            [tree],
            SnippetStubReferences.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var withAnalyzers = compilation.WithAnalyzers(AllRoslynAnalyzers);
        return await withAnalyzers.GetAnalyzerDiagnosticsAsync();
    }

    private static string WrapRoslynSnippet(string ruleId, string snippet, bool isAfter)
    {
        const string sharedUsings = """
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Reflection;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;
            using BepInEx;
            using BepInEx.Unity.IL2CPP;
            using EFT;
            using EFT.Quests;
            using HarmonyLib;
            using Il2CppInterop.Runtime.Attributes;
            using Il2CppInterop.Runtime.Injection;
            using Il2CppInterop.Runtime.InteropTypes;
            using Il2CppInterop.Runtime.InteropTypes.Arrays;
            using Il2CppInterop.Runtime.InteropTypes.Fields;
            using SPTushonka.Reflection.Il2Cpp;
            using SPTushonka.Reflection.Patching;
            using UnityEngine;
            using UnityEngine.EventSystems;
            """;

        return ruleId switch
        {
            RuleIds.Sptil001BaseUnityPluginOnIl2Cpp => $$"""
                {{sharedUsings}}
                namespace Proof;
                [BepInPlugin("com.author.proof", "Proof", "1.0.0")]
                {{snippet}}
                """,

            RuleIds.Sptil002StrandedUnityMessageOnBasePlugin => $$"""
                {{sharedUsings}}
                namespace Proof;
                public sealed class MyUpdateBehaviour : MonoBehaviour { public MyUpdateBehaviour(IntPtr p) : base(p) { } }
                [BepInPlugin("com.author.proof", "Proof", "1.0.0")]
                {{snippet}}
                """,

            RuleIds.Sptil003BepInDependencyRangeOrLegacyGuid => $$"""
                {{sharedUsings}}
                namespace Proof;
                [BepInPlugin("com.author.proof", "Proof", "1.0.0")]
                {{snippet}}
                public sealed class MyPlugin : BasePlugin { public override void Load() { } }
                """,

            RuleIds.Sptil004RemovedPatchKind or RuleIds.Sptil005TripleUnderscoreField or RuleIds.Sptil006PatchSignatureMismatch => $$"""
                {{sharedUsings}}
                namespace Proof;
                public sealed class SamplePatch : ModulePatch
                {
                    protected override MethodBase GetTargetMethod() => typeof(Player).GetMethod(nameof(Player.Act))!;
                    {{snippet}}
                }
                """,

            RuleIds.Sptil007SyntheticOrFieldAccessorTarget or RuleIds.Sptil008InlinedTarget or RuleIds.Sptil009GenericSharedBody or RuleIds.Sptil034UnfilteredIl2CppConstructorLookup or RuleIds.Sptil035InheritedPatchReflectedType => $$"""
                {{sharedUsings}}
                namespace Proof;
                public sealed class SamplePatch : ModulePatch
                {
                    {{snippet}}
                    [PatchPrefix] private static bool Prefix() => true;
                }
                """,

            RuleIds.Sptil037CoroutinePrefixSkipWithoutResult => $$"""
                {{sharedUsings}}
                namespace Proof;
                public sealed class SamplePatch : ModulePatch
                {
                    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Minefield), nameof(Minefield.FireCoroutine))!;
                    private static Il2CppSystem.Collections.IEnumerator EmptyCoroutine() => null!;
                    {{snippet}}
                }
                """,

            RuleIds.Sptil010MissingIntPtrConstructor or RuleIds.Sptil012UnsupportedIl2CppExportSignature or RuleIds.Sptil016NativeJsonPlainField or RuleIds.Sptil025CustomEnumInIl2CppGeneric or RuleIds.Sptil030GenericManagedIl2CppSubclass or RuleIds.Sptil032PlainClassImplementsIl2CppInterface => $$"""
                {{sharedUsings}}
                namespace Proof;
                {{snippet}}
                """,

            RuleIds.Sptil031NullValueTypeSetter => $$"""
                {{sharedUsings}}
                namespace Proof;
                public static class Probe { public static void Run(Player player) { {{snippet}} } }
                """,

            RuleIds.Sptil033ManagedLockOnIl2CppWrapper => isAfter
                ? $$"""
                    {{sharedUsings}}
                    namespace Proof;
                    public static class Probe
                    {
                        private static void UpdateState() { }
                        {{snippet.Split('\n')[0]}}
                        public static void Run(Player player)
                        {
                            {{string.Join('\n', snippet.Split('\n').Skip(1))}}
                        }
                    }
                    """
                : $$"""
                    {{sharedUsings}}
                    namespace Proof;
                    public static class Probe
                    {
                        private static void UpdateState() { }
                        public static void Run(Player player) { {{snippet}} }
                    }
                    """,

            RuleIds.Sptil011MissingInvokeBaseConstructor => $$"""
                {{sharedUsings}}
                namespace Proof;
                public sealed class CustomController : NativeController
                {
                    public CustomController(IntPtr p) : base(p) { }
                    {{snippet}}
                }
                """,

            RuleIds.Sptil013InvalidIl2CppCastOrPattern => $$"""
                {{sharedUsings}}
                namespace Proof;
                public static class Probe { public static void Run(Il2CppSystem.Object il2cppObj) { {{snippet}} } }
                """,

            RuleIds.Sptil014AddDisposableDelegateBinding => $$"""
                {{sharedUsings}}
                namespace Proof;
                public static class Probe
                {
                    private static readonly CompositeDisposable UI = new(IntPtr.Zero);
                    private static void Unsubscribe() { }
                    public static void Run() { {{snippet}} }
                }
                """,

            RuleIds.Sptil015UnclonedValueTypeMutation => $$"""
                {{sharedUsings}}
                namespace Proof;
                public static class Probe
                {
                    public static void Run(MongoID baseMongoId, Il2CppReferenceArray<StateBox> states, int i)
                    {
                        {{snippet}}
                    }
                }
                """,

            RuleIds.Sptil017NonPointerBaseConstructor => $$"""
                {{sharedUsings}}
                namespace Proof;
                public sealed class CustomPayload : NativeController
                {
                    public CustomPayload(IntPtr p) : base(p) { }
                    {{snippet}}
                }
                """,

            RuleIds.Sptil018ManagedJsonOnIl2Cpp => $$"""
                {{sharedUsings}}
                namespace Proof;
                public static class Probe { public static void Run(Player raidSettings) { {{snippet}} _ = json; } }
                """,

            RuleIds.Sptil019UndisposedIl2CppThreadScope => $$"""
                {{sharedUsings}}
                namespace Proof;
                public static class Probe
                {
                    private static void ReadGameState() { }
                    public static void Run() { {{snippet}} }
                }
                """,

            RuleIds.Sptil020MissingDerivedConstructorBody => $$"""
                {{sharedUsings}}
                namespace Proof;
                public sealed class CustomWrapper : NativeController
                {
                    private readonly bool _initialized;
                    public CustomWrapper(IntPtr p) : base(p) { }
                    {{snippet}}
                }
                """,

            RuleIds.Sptil021ClrFieldReflectionOnIl2CppWrapper => isAfter
                ? $$"""
                    {{sharedUsings}}
                    namespace Proof;
                    public static class Probe { public static void Run(EquipmentTab equipmentTab) { {{snippet}} _ = slotViews; } }
                    """
                : $$"""
                    {{sharedUsings}}
                    namespace Proof;
                    public static class Probe { {{snippet}} }
                    """,

            RuleIds.Sptil022LegacyChainloaderApi => $$"""
                using BepInEx.Logging;
                {{snippet.Split('\n')[0]}}
                namespace Proof;
                public static class Probe
                {
                    private static readonly ManualLogSource Log = new();
                    public static void Run()
                    {
                        {{string.Join('\n', snippet.Split('\n').Skip(1))}}
                    }
                }
                """,

            RuleIds.Sptil023BareAwaitOnIl2CppTask => $$"""
                using System.Threading.Tasks;
                using EFT;
                {{(isAfter ? "using SPTushonka.Reflection.Il2Cpp;" : string.Empty)}}
                namespace Proof;
                public static class Probe
                {
                    public static async Task Run(InventoryController itemController, object operationResult)
                    {
                        {{string.Join('\n', snippet.Split('\n').Where(static l => !l.TrimStart().StartsWith("using ", StringComparison.Ordinal)))}}
                    }
                }
                """,

            RuleIds.Sptil024IncompleteIl2CppInterfaceRegistration => $$"""
                {{sharedUsings}}
                namespace Proof;
                public sealed class MyTrigger : MonoBehaviour, IPointerClickHandler { public MyTrigger(IntPtr p) : base(p) { } }
                public static class Probe { public static void Run() { {{snippet}} } }
                """,

            RuleIds.Sptil026ManagedArrayOutBuffer => $$"""
                {{sharedUsings}}
                namespace Proof;
                public static class Probe { public static void Run(RectTransform rectTransform) { {{snippet}} } }
                """,

            RuleIds.Sptil027ConditionalWeakTableOnIl2Cpp => $$"""
                {{sharedUsings}}
                namespace Proof;
                public sealed class ExtraState { }
                public static class Probe { {{snippet}} }
                """,

            RuleIds.Sptil028ClrTypeInIl2CppReflectionSignature => $$"""
                {{sharedUsings}}
                namespace Proof;
                public static class Probe { public static void Run() { {{snippet}} _ = method; } }
                """,

            RuleIds.Sptil029InterfaceReferenceEquality => $$"""
                {{sharedUsings}}
                namespace Proof;
                public static class Probe
                {
                    private static void Apply() { }
                    public static void Run(IItemOwner? currentOwner, IItemOwner? targetOwner) { {{snippet}} }
                }
                """,

            _ => throw new InvalidOperationException($"No Roslyn snippet wrapper configured for {ruleId}."),
        };
    }

    private static string MaterializeManifestSnippetProject(string ruleId, string dir, string snippet)
    {
        var csprojPath = Path.Combine(dir, "SnippetMod.csproj");
        const string cleanNugetConfig = """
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
                  <package pattern="SPTushonka.*" />
                </packageSource>
                <packageSource key="NuGet">
                  <package pattern="*" />
                </packageSource>
              </packageSourceMapping>
            </configuration>
            """;

        if (ruleId == RuleIds.NuGetSourceMapping)
        {
            var nugetXml = snippet.Contains("<packageSourceMapping>", StringComparison.Ordinal)
                ? $$"""
                    <configuration>
                      <packageSources>
                        <add key="NuGet" value="https://api.nuget.org/v3/index.json" />
                        <add key="SP-Tushonka" value="https://nuget.sp-tushonka.com/v3/index.json" />
                      </packageSources>
                      {{snippet}}
                    </configuration>
                    """
                : $$"""
                    <configuration>
                      {{snippet}}
                    </configuration>
                    """;
            File.WriteAllText(Path.Combine(dir, "nuget.config"), nugetXml);
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.104" />
                    <PackageReference Include="SPTushonka.Modules" Version="5.0.*" />
                  </ItemGroup>
                </Project>
                """);
            return csprojPath;
        }

        File.WriteAllText(Path.Combine(dir, "nuget.config"), cleanNugetConfig);

        switch (ruleId)
        {
            case RuleIds.TargetFrameworkMismatch:
                File.WriteAllText(
                    csprojPath,
                    $$"""
                    <Project Sdk="Microsoft.NET.Sdk">
                      <PropertyGroup>{{snippet}}</PropertyGroup>
                      <ItemGroup><PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.104" /></ItemGroup>
                    </Project>
                    """);
                break;

            case RuleIds.ServerPackageTrap:
            case RuleIds.PrePatchVersionGate:
            case RuleIds.InteropAssemblyShadow:
            case RuleIds.LegacyFramework:
                File.WriteAllText(
                    csprojPath,
                    $$"""
                    <Project Sdk="Microsoft.NET.Sdk">
                      <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                      <ItemGroup>
                        <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.104" />
                        {{snippet}}
                      </ItemGroup>
                    </Project>
                    """);
                break;

            case RuleIds.LegacySptGuid:
                File.WriteAllText(
                    csprojPath,
                    """
                    <Project Sdk="Microsoft.NET.Sdk">
                      <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                      <ItemGroup><PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.104" /></ItemGroup>
                    </Project>
                    """);
                File.WriteAllText(Path.Combine(dir, "Plugin.cs"), $"namespace Proof;\n{snippet}\npublic class P {{ }}");
                break;

            case RuleIds.LegacySptDataPath:
                File.WriteAllText(
                    csprojPath,
                    """
                    <Project Sdk="Microsoft.NET.Sdk">
                      <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                      <ItemGroup><PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.104" /></ItemGroup>
                    </Project>
                    """);
                File.WriteAllText(Path.Combine(dir, "Paths.cs"), $"using System.IO;\nnamespace Proof;\npublic static class P {{ public static void Run(string rootDir) {{ {snippet} }} }}");
                break;

            default:
                throw new InvalidOperationException($"No manifest snippet harness for {ruleId}.");
        }

        return csprojPath;
    }
}
