using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace SptIl2CppDoctor.Analyzers.Tests.TestHelpers;

internal static class AnalyzerTestHarness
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

        var refs = new List<MetadataReference>();
        foreach (var path in trusted.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (wanted.Contains(Path.GetFileName(path)))
            {
                refs.Add(MetadataReference.CreateFromFile(path));
            }
        }

        return refs;
    });

    public static readonly Lazy<MetadataReference> BepInExCoreReference = new(() =>
        CompileStubReference(
            "BepInEx.Core",
            """
            using System;
            using System.Collections.Generic;

            namespace BepInEx.Logging
            {
                public sealed class ManualLogSource
                {
                    public void LogInfo(object data) { }
                }
            }

            namespace BepInEx.Configuration
            {
                public sealed class ConfigFile { }
            }

            namespace BepInEx.Bootstrap
            {
                public abstract class BaseChainloader<TPlugin>
                {
                    public Dictionary<string, PluginInfo> Plugins { get; } = new();
                    public List<string> DependencyErrors { get; } = new();
                }
            }

            namespace BepInEx
            {
                public sealed class PluginInfo
                {
                    public BepInPlugin Metadata { get; set; } = new("stub", "Stub", "1.0.0");
                    public object? Instance { get; set; }
                }

                [AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
                public sealed class BepInPlugin : Attribute
                {
                    public BepInPlugin(string GUID, string Name, string Version)
                    {
                        this.GUID = GUID;
                        this.Name = Name;
                        this.Version = Version;
                    }

                    public string GUID { get; }
                    public string Name { get; }
                    public string Version { get; }
                }

                [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
                public sealed class BepInDependency : Attribute
                {
                    [Flags]
                    public enum DependencyFlags
                    {
                        HardDependency = 1,
                        SoftDependency = 2,
                    }

                    public BepInDependency(string DependencyGUID, DependencyFlags Flags = DependencyFlags.HardDependency)
                    {
                        this.DependencyGUID = DependencyGUID;
                        this.Flags = Flags;
                    }

                    public BepInDependency(string guid, string version)
                    {
                        this.DependencyGUID = guid;
                        this.VersionRange = version;
                        this.Flags = DependencyFlags.HardDependency;
                    }

                    public string DependencyGUID { get; }
                    public DependencyFlags Flags { get; }
                    public string? VersionRange { get; }
                }
            }
            """));

    public static readonly Lazy<MetadataReference> BepInExIl2CppReference = new(() =>
        CompileStubReference(
            "BepInEx.Unity.IL2CPP",
            """
            using BepInEx.Bootstrap;
            using BepInEx.Configuration;
            using BepInEx.Logging;

            namespace BepInEx.Unity.IL2CPP
            {
                public abstract class BasePlugin
                {
                    public ManualLogSource Log { get; } = new ManualLogSource();
                    public ConfigFile Config { get; } = new ConfigFile();
                    public abstract void Load();
                    public virtual bool Unload() => false;
                    public T AddComponent<T>() => default!;
                }

                public class IL2CPPChainloader : BaseChainloader<BasePlugin>
                {
                    public static IL2CPPChainloader Instance { get; set; } = new();
                    public static T AddUnityComponent<T>() => default!;
                }
            }
            """,
            [BepInExCoreReference.Value]));

    public static readonly Lazy<MetadataReference> LegacyBepInExMonoReference = new(() =>
        CompileStubReference(
            "BepInEx",
            """
            using System.Collections.Generic;

            namespace BepInEx
            {
                public abstract class BaseUnityPlugin { }
            }

            namespace BepInEx.Bootstrap
            {
                public static class Chainloader
                {
                    public static Dictionary<string, object> PluginInfos { get; } = new();
                    public static List<string> DependencyErrors { get; } = new();
                    public static object? ManagerObject { get; }
                }
            }
            """));

    public static readonly Lazy<MetadataReference> BepInEx6MonoReference = new(() =>
        CompileStubReference(
            "BepInEx.Unity.Mono",
            """
            namespace BepInEx.Unity.Mono
            {
                public abstract class BaseUnityPlugin { }
            }
            """));

    private const string Il2CppInteropRuntimeStubSource = """
        using System;
        using System.Collections.Generic;

        namespace Il2CppInterop.Common.Attributes
        {
            [AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor, Inherited = false)]
            public class InlinedIntoAttribute : Attribute
            {
                public readonly string[] Callers;
                public readonly int Count;
                public readonly int DirectCalls;
                public readonly string? ForwardsTo;

                public InlinedIntoAttribute(string[] callers, int count, int directCalls, string? forwardsTo)
                {
                    Callers = callers;
                    Count = count;
                    DirectCalls = directCalls;
                    ForwardsTo = forwardsTo;
                }
            }

            [AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor, Inherited = false)]
            public sealed class CallerCountAttribute : Attribute
            {
                public CallerCountAttribute(int count) { }
            }

            [AttributeUsage(AttributeTargets.All, Inherited = false)]
            public sealed class ObfuscatedNameAttribute : Attribute
            {
                public ObfuscatedNameAttribute(string obfuscatedName) { }
            }

            [AttributeUsage(AttributeTargets.All, Inherited = false)]
            public sealed class OriginalNameAttribute : Attribute
            {
                public OriginalNameAttribute(string assemblyName, string @namespace, string name) { }
            }

            [AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor, Inherited = false)]
            public sealed class CachedScanResultsAttribute : Attribute
            {
                public int RefRangeStart { get; set; }
                public int RefRangeEnd { get; set; }
                public int XrefRangeStart { get; set; }
                public int XrefRangeEnd { get; set; }
            }
        }

        namespace Il2CppInterop.Runtime.InteropTypes
        {
            public interface IIl2CppObjectBase { }

            public class Il2CppObjectBase : IIl2CppObjectBase
            {
                public Il2CppObjectBase(IntPtr pointer) { }
                public T? TryCast<T>() where T : class => default;
                public T Cast<T>() where T : class => default!;
                public T Unbox<T>() where T : unmanaged => default;
            }
        }

        namespace Il2CppInterop.Runtime.Injection
        {
            using Il2CppInterop.Runtime.InteropTypes;

            public static class ClassInjector
            {
                public static IntPtr DerivedConstructorPointer<T>() => IntPtr.Zero;
                public static void DerivedConstructorBody(Il2CppObjectBase objectBase) { }
                public static void InvokeBaseConstructor(Il2CppObjectBase instance, params object?[] arguments) { }
                public static void InvokeBaseConstructor<TBase>(Il2CppObjectBase instance, params object?[] arguments) where TBase : Il2CppObjectBase { }
                public static void RegisterTypeInIl2Cpp<T>() where T : class { }
                public static void RegisterTypeInIl2Cpp<T>(RegisterTypeOptions options) where T : class { }
                public static void RegisterTypeInIl2Cpp(Type type, RegisterTypeOptions options) { }
            }

            public static class EnumInjector
            {
                public static void RegisterEnumInIl2Cpp<TEnum>(bool logSuccess = true) where TEnum : Enum => _ = logSuccess;
                public static void RegisterEnumInIl2Cpp(Type type, bool logSuccess = true) { _ = type; _ = logSuccess; }
                public static void InjectEnumValues<T>(Dictionary<string, object> values) where T : Enum => _ = values;
            }

            public sealed class Il2CppInterfaceCollection
            {
                public Il2CppInterfaceCollection(IEnumerable<Type> interfaces) { }
                public static implicit operator Il2CppInterfaceCollection(Type[] interfaces) => new(interfaces);
            }

            public sealed class RegisterTypeOptions
            {
                public Il2CppInterfaceCollection? Interfaces { get; init; }
            }
        }

        namespace Il2CppInterop.Runtime.InteropTypes.Arrays
        {
            using Il2CppInterop.Runtime.InteropTypes;

            public abstract class Il2CppArrayBase<T> : Il2CppObjectBase
            {
                protected Il2CppArrayBase(IntPtr pointer) : base(pointer) { }
                public virtual T this[int index] { get => default!; set { } }
                public int Length => 0;
            }

            public sealed class Il2CppStructArray<T> : Il2CppArrayBase<T> where T : unmanaged
            {
                public Il2CppStructArray(IntPtr pointer) : base(pointer) { }
                public Il2CppStructArray(long size) : base(IntPtr.Zero) { }
                public static implicit operator T[](Il2CppStructArray<T> arr) => Array.Empty<T>();
                public static implicit operator Il2CppStructArray<T>(T[] arr) => new Il2CppStructArray<T>(IntPtr.Zero);
            }

            public sealed class Il2CppReferenceArray<T> : Il2CppArrayBase<T>
            {
                public Il2CppReferenceArray(IntPtr pointer) : base(pointer) { }
                public Il2CppReferenceArray(long size) : base(IntPtr.Zero) { }
                public static implicit operator T[](Il2CppReferenceArray<T> arr) => Array.Empty<T>();
                public static implicit operator Il2CppReferenceArray<T>(T[] arr) => new Il2CppReferenceArray<T>(IntPtr.Zero);
            }

            public sealed class Il2CppStringArray : Il2CppArrayBase<string>
            {
                public Il2CppStringArray(IntPtr pointer) : base(pointer) { }
                public Il2CppStringArray(long size) : base(IntPtr.Zero) { }
                public static implicit operator string[](Il2CppStringArray arr) => Array.Empty<string>();
                public static implicit operator Il2CppStringArray(string[] arr) => new Il2CppStringArray(IntPtr.Zero);
            }
        }

        namespace Il2CppInterop.Runtime.Attributes
        {
            [AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor | AttributeTargets.Property | AttributeTargets.Event)]
            public sealed class HideFromIl2CppAttribute : Attribute { }
        }

        namespace Il2CppInterop.Runtime.InteropTypes.Fields
        {
            using Il2CppInterop.Runtime.InteropTypes;

            public class Il2CppStringField
            {
                public string? Value { get => Get(); set => Set(value!); }
                public string? Get() => null;
                public void Set(string value) { }
                public static implicit operator string?(Il2CppStringField field) => field.Get();
            }

            public class Il2CppValueField<T> where T : unmanaged
            {
                public T Value { get => Get(); set => Set(value); }
                public T Get() => default;
                public void Set(T value) { }
                public static implicit operator T(Il2CppValueField<T> field) => field.Get();
            }

            public class Il2CppReferenceField<TRefObj> where TRefObj : class
            {
                public TRefObj? Value { get => Get(); set => Set(value!); }
                public TRefObj? Get() => default;
                public void Set(TRefObj value) { }
                public static implicit operator TRefObj?(Il2CppReferenceField<TRefObj> field) => field.Get();
            }
        }

        namespace Il2CppInterop.Runtime
        {
            public static class Il2CppType
            {
                public static Il2CppSystem.Type Of<T>() => new Il2CppSystem.Type(IntPtr.Zero);
                public static Il2CppSystem.Type From(System.Type type) => new Il2CppSystem.Type(IntPtr.Zero);
            }
        }

        namespace Il2CppSystem
        {
            using Il2CppInterop.Runtime.InteropTypes;

            public class Object : Il2CppObjectBase
            {
                public Object(IntPtr pointer) : base(pointer) { }
            }

            public class Type : Object
            {
                public Type(IntPtr pointer) : base(pointer) { }
                public object? GetField(string name) => null;
                public object? GetField(string name, int bindingAttr) => null;
                public object[] GetFields() => Array.Empty<object>();
                public object[] GetFields(int bindingAttr) => Array.Empty<object>();
            }

            public class ValueType : Object
            {
                public ValueType(IntPtr pointer) : base(pointer) { }
            }

            public abstract class Enum : ValueType
            {
                protected Enum(IntPtr pointer) : base(pointer) { }
                public bool HasFlag { get; set; }
            }

            public sealed class Nullable<T> : ValueType
            {
                public Nullable(IntPtr pointer) : base(pointer) { }
                public Nullable() : base(IntPtr.Zero) { }
                public Nullable(T value) : base(IntPtr.Zero) { Value = value; HasValue = true; }
                public bool HasValue { get; set; }
                public T Value { get; set; } = default!;
            }

            public class Exception : Object
            {
                public Exception(IntPtr pointer) : base(pointer) { }
            }

            public class Action : Object
            {
                public Action(IntPtr pointer) : base(pointer) { }
                public static implicit operator Action(System.Action managed) => new Action(IntPtr.Zero);
            }

            public interface IDisposable : IIl2CppObjectBase, System.IDisposable { }
        }

        namespace Il2CppSystem.Collections
        {
            using Il2CppInterop.Runtime.InteropTypes;

            public interface IEnumerator : IIl2CppObjectBase, System.Collections.IEnumerator { }
            public interface IEnumerable : IIl2CppObjectBase, System.Collections.IEnumerable { }
        }

        namespace Il2CppSystem.Collections.Generic
        {
            using Il2CppInterop.Runtime.InteropTypes;

            public interface IEnumerable<T> : IIl2CppObjectBase, System.Collections.Generic.IEnumerable<T> { }

            public class List<T> : Il2CppSystem.Object, IEnumerable<T>, System.Collections.Generic.IList<T>
            {
                public List(IntPtr pointer) : base(pointer) { }
                public T this[int index] { get => default!; set { } }
                public int Count => 0;
                public bool IsReadOnly => false;
                public void Add(T item) { }
                public void Clear() { }
                public bool Contains(T item) => false;
                public void CopyTo(T[] array, int arrayIndex) { }
                public System.Collections.Generic.IEnumerator<T> GetEnumerator() => System.Linq.Enumerable.Empty<T>().GetEnumerator();
                public int IndexOf(T item) => -1;
                public void Insert(int index, T item) { }
                public bool Remove(T item) => false;
                public void RemoveAt(int index) { }
                System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
            }

            public class Dictionary<TKey, TValue> : Il2CppSystem.Object
            {
                public Dictionary(IntPtr pointer) : base(pointer) { }
            }
        }
        """;

    public static readonly Lazy<MetadataReference> Il2CppInteropRuntimeReference = new(() =>
        CompileStubReference("Il2CppInterop.Runtime", Il2CppInteropRuntimeStubSource));

    public static PortableExecutableReference CreateVersionedIl2CppInteropRuntimeReference(string assemblyVersion) =>
        CompileStubReference(
            "Il2CppInterop.Runtime",
            Il2CppInteropRuntimeStubSource.Replace(
                "namespace Il2CppInterop.Common.Attributes",
                $"[assembly: System.Reflection.AssemblyVersion(\"{assemblyVersion}\")]\n\nnamespace Il2CppInterop.Common.Attributes",
                StringComparison.Ordinal));

    public static readonly Lazy<MetadataReference> UnityEngineIl2CppReference = new(() =>
        CompileStubReference(
            "UnityEngine.CoreModule",
            """
            using System;
            using Il2CppInterop.Runtime.InteropTypes;

            namespace UnityEngine
            {
                public class Object : Il2CppObjectBase
                {
                    public Object(IntPtr pointer) : base(pointer) { }
                }

                public class Component : Object
                {
                    public Component(IntPtr pointer) : base(pointer) { }
                }

                public class Behaviour : Component
                {
                    public Behaviour(IntPtr pointer) : base(pointer) { }
                }

                public class MonoBehaviour : Behaviour
                {
                    public MonoBehaviour(IntPtr pointer) : base(pointer) { }
                }

                public class ScriptableObject : Object
                {
                    public ScriptableObject(IntPtr pointer) : base(pointer) { }
                }

                public class GameObject : Object
                {
                    public GameObject(IntPtr pointer) : base(pointer) { }
                }

                public class Collider : Component
                {
                    public Collider(IntPtr pointer) : base(pointer) { }
                }

                public struct ContactPoint
                {
                    public float x, y, z;
                }

                public class Collision : Il2CppObjectBase
                {
                    public Collision(IntPtr pointer) : base(pointer) { }
                    public int GetContacts(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<ContactPoint> contacts) => 0;
                }

                public class Collider2D : Component
                {
                    public Collider2D(IntPtr pointer) : base(pointer) { }
                }

                public class Collision2D : Il2CppObjectBase
                {
                    public Collision2D(IntPtr pointer) : base(pointer) { }
                }

                public class ControllerColliderHit : Il2CppObjectBase
                {
                    public ControllerColliderHit(IntPtr pointer) : base(pointer) { }
                }

                public class RenderTexture : Object
                {
                    public RenderTexture(IntPtr pointer) : base(pointer) { }
                }
            }
            """,
            [Il2CppInteropRuntimeReference.Value]));

    public static readonly Lazy<MetadataReference> SptReflectionReference = new(() =>
        CompileStubReference(
            "SPTushonka.Reflection",
            """
            using System;
            using System.Reflection;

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
            }

            namespace SPTushonka.Reflection.Il2Cpp
            {
                public static class Il2CppMethods
                {
                    public static MethodInfo? ByNativeName(Type type, string nativeName) => null;
                }
            }

            namespace SPTushonka.Reflection.Utils
            {
                public static class PatchConstants
                {
                    public static BindingFlags PrivateFlags => BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                    public static Type[] EftTypes => Type.EmptyTypes;
                }
            }
            """));

    public static readonly Lazy<MetadataReference> HarmonyReference = new(() =>
        CompileStubReference(
            "0Harmony",
            """
            using System;
            using System.Reflection;

            namespace HarmonyLib
            {
                public enum MethodType
                {
                    Normal = 0,
                    Getter = 1,
                    Setter = 2,
                    Constructor = 3,
                    StaticConstructor = 4,
                    Enumerator = 5,
                    Async = 6,
                }

                public enum ArgumentType
                {
                    Normal = 0,
                    Ref = 1,
                    Out = 2,
                    Pointer = 3,
                }

                [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method | AttributeTargets.Delegate, AllowMultiple = true)]
                public class HarmonyPatch : Attribute
                {
                    public HarmonyPatch() { }
                    public HarmonyPatch(Type declaringType) { }
                    public HarmonyPatch(Type declaringType, Type[] argumentTypes) { }
                    public HarmonyPatch(Type declaringType, string methodName) { }
                    public HarmonyPatch(Type declaringType, string methodName, params Type[] argumentTypes) { }
                    public HarmonyPatch(Type declaringType, string methodName, Type[] argumentTypes, ArgumentType[] argumentVariations) { }
                    public HarmonyPatch(Type declaringType, MethodType methodType) { }
                    public HarmonyPatch(Type declaringType, MethodType methodType, params Type[] argumentTypes) { }
                    public HarmonyPatch(Type declaringType, MethodType methodType, Type[] argumentTypes, ArgumentType[] argumentVariations) { }
                    public HarmonyPatch(Type declaringType, string methodName, MethodType methodType) { }
                    public HarmonyPatch(string methodName) { }
                    public HarmonyPatch(string methodName, params Type[] argumentTypes) { }
                    public HarmonyPatch(string methodName, Type[] argumentTypes, ArgumentType[] argumentVariations) { }
                    public HarmonyPatch(string methodName, MethodType methodType) { }
                    public HarmonyPatch(MethodType methodType) { }
                    public HarmonyPatch(MethodType methodType, params Type[] argumentTypes) { }
                    public HarmonyPatch(MethodType methodType, Type[] argumentTypes, ArgumentType[] argumentVariations) { }
                    public HarmonyPatch(string typeName, string methodName, MethodType methodType = MethodType.Normal) { }
                }

                [AttributeUsage(AttributeTargets.Method)]
                public sealed class HarmonyPrefix : Attribute { }

                [AttributeUsage(AttributeTargets.Method)]
                public sealed class HarmonyPostfix : Attribute { }

                [AttributeUsage(AttributeTargets.Method)]
                public sealed class HarmonyFinalizer : Attribute { }

                [AttributeUsage(AttributeTargets.Method)]
                public sealed class HarmonyTranspiler : Attribute { }

                [AttributeUsage(AttributeTargets.Method)]
                public sealed class HarmonyILManipulator : Attribute { }

                [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
                public sealed class HarmonyReversePatch : Attribute { }

                [AttributeUsage(AttributeTargets.Method)]
                public sealed class HarmonyTargetMethod : Attribute { }

                [AttributeUsage(AttributeTargets.Method)]
                public sealed class HarmonyTargetMethods : Attribute { }

                [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method | AttributeTargets.Parameter, AllowMultiple = true)]
                public sealed class HarmonyArgument : Attribute
                {
                    public HarmonyArgument(string originalName) { }
                    public HarmonyArgument(int index) { }
                    public HarmonyArgument(string originalName, string newName) { }
                    public HarmonyArgument(int index, string newName) { }
                }

                public sealed class HarmonyMethod
                {
                    public HarmonyMethod(MethodInfo? method, int priority = -1, string[]? before = null, string[]? after = null, bool? debug = null) { }
                    public HarmonyMethod(Delegate method, int priority = -1, string[]? before = null, string[]? after = null, bool? debug = null) { }
                    public HarmonyMethod(Type type, string name, Type[]? parameters = null) { }
                }

                public sealed class Harmony
                {
                    public Harmony(string id) { }
                    public MethodInfo? Patch(
                        MethodBase? original,
                        HarmonyMethod? prefix = null,
                        HarmonyMethod? postfix = null,
                        HarmonyMethod? transpiler = null,
                        HarmonyMethod? finalizer = null,
                        HarmonyMethod? ilmanipulator = null) => null;
                }

                public static class AccessTools
                {
                    public delegate ref F FieldRef<in T, F>(T instance);
                    public delegate ref F FieldRef<F>();

                    public static readonly BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
                    public static readonly BindingFlags allDeclared = all | BindingFlags.DeclaredOnly;

                    public static Type? TypeByName(string name) => null;
                    public static MethodInfo? Method(Type type, string name, Type[]? parameters = null, Type[]? generics = null) => null;
                    public static MethodInfo? Method(string typeColonMethodname, Type[]? parameters = null, Type[]? generics = null) => null;
                    public static MethodInfo? DeclaredMethod(Type type, string name, Type[]? parameters = null, Type[]? generics = null) => null;
                    public static MethodInfo? DeclaredMethod(string typeColonMethodname, Type[]? parameters = null, Type[]? generics = null) => null;
                    public static PropertyInfo? Property(Type type, string name) => null;
                    public static PropertyInfo? DeclaredProperty(Type type, string name) => null;
                    public static MethodInfo? PropertyGetter(Type type, string name) => null;
                    public static MethodInfo? PropertyGetter(string typeColonPropertyname) => null;
                    public static MethodInfo? DeclaredPropertyGetter(Type type, string name) => null;
                    public static MethodInfo? PropertySetter(Type type, string name) => null;
                    public static MethodInfo? PropertySetter(string typeColonPropertyname) => null;
                    public static MethodInfo? DeclaredPropertySetter(Type type, string name) => null;
                    public static ConstructorInfo? Constructor(Type type, Type[]? parameters = null, bool searchForStatic = false) => null;
                    public static ConstructorInfo? DeclaredConstructor(Type type, Type[]? parameters = null, bool searchForStatic = false) => null;
                    public static System.Collections.Generic.List<ConstructorInfo> GetDeclaredConstructors(Type type, bool? searchForStatic = null) => new();
                    public static MethodInfo? EnumeratorMoveNext(MethodBase method) => null;
                    public static FieldInfo? Field(Type type, string name) => null;
                    public static FieldInfo? Field(string typeColonFieldname) => null;
                    public static FieldInfo? DeclaredField(Type type, string name) => null;
                    public static FieldInfo? DeclaredField(Type type, int idx) => null;
                    public static FieldInfo? DeclaredField(string typeColonFieldname) => null;
                    public static FieldRef<T, F> FieldRefAccess<T, F>(string fieldName) => default!;
                    public static FieldRef<T, F> FieldRefAccess<T, F>(FieldInfo fieldInfo) => default!;
                    public static ref F FieldRefAccess<T, F>(T instance, string fieldName) => throw new NotImplementedException();
                    public static ref F FieldRefAccess<T, F>(T instance, FieldInfo fieldInfo) => throw new NotImplementedException();
                    public static FieldRef<object, F> FieldRefAccess<F>(Type instanceType, string fieldName) => default!;
                    public static FieldRef<object, F> FieldRefAccess<F>(string typeColonFieldname) => default!;
                    public static ref F StaticFieldRefAccess<T, F>(string fieldName) => throw new NotImplementedException();
                    public static ref F StaticFieldRefAccess<T, F>(FieldInfo fieldInfo) => throw new NotImplementedException();
                    public static ref F StaticFieldRefAccess<F>(Type type, string fieldName) => throw new NotImplementedException();
                    public static ref F StaticFieldRefAccess<F>(string typeColonFieldname) => throw new NotImplementedException();
                    public static FieldRef<F> StaticFieldRefAccess<F>(FieldInfo fieldInfo) => default!;
                    public static System.Collections.Generic.List<FieldInfo> GetDeclaredFields(Type type) => new();
                    public static System.Collections.Generic.List<string> GetFieldNames(Type type) => new();
                    public static System.Collections.Generic.List<string> GetFieldNames(object instance) => new();
                }
            }
            """));

    public static CSharpCompilation CreateModCompilation(
        string csharpSource,
        bool includeBepInExIl2Cpp = true,
        bool includeLegacyMonoBepInEx = false,
        bool includeBepInEx6Mono = false,
        IEnumerable<MetadataReference>? extraReferences = null,
        MetadataReference? il2CppInteropRuntimeReference = null)
    {
        return CreateMultiFileModCompilation(
            [csharpSource],
            includeBepInExIl2Cpp,
            includeLegacyMonoBepInEx,
            includeBepInEx6Mono,
            extraReferences,
            il2CppInteropRuntimeReference);
    }

    public static CSharpCompilation CreateMultiFileModCompilation(
        IEnumerable<string> csharpSources,
        bool includeBepInExIl2Cpp = true,
        bool includeLegacyMonoBepInEx = false,
        bool includeBepInEx6Mono = false,
        IEnumerable<MetadataReference>? extraReferences = null,
        MetadataReference? il2CppInteropRuntimeReference = null)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var syntaxTrees = csharpSources
            .Select((src, idx) => CSharpSyntaxTree.ParseText(src, parseOptions, path: $"Source{idx}.cs"))
            .ToArray();

        var refs = new List<MetadataReference>(CoreBclReferences.Value)
        {
            BepInExCoreReference.Value,
            il2CppInteropRuntimeReference ?? Il2CppInteropRuntimeReference.Value,
            UnityEngineIl2CppReference.Value,
            SptReflectionReference.Value,
            HarmonyReference.Value,
        };

        if (includeBepInExIl2Cpp)
        {
            refs.Add(BepInExIl2CppReference.Value);
        }

        if (includeLegacyMonoBepInEx)
        {
            refs.Add(LegacyBepInExMonoReference.Value);
        }

        if (includeBepInEx6Mono)
        {
            refs.Add(BepInEx6MonoReference.Value);
        }

        if (extraReferences is not null)
        {
            refs.AddRange(extraReferences);
        }

        return CSharpCompilation.Create(
            assemblyName: "SampleClientMod",
            syntaxTrees: syntaxTrees,
            references: refs,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    public static PortableExecutableReference CompileInteropStubReference(
        string assemblyName,
        string source,
        bool metadataOnly = false)
    {
        return CompileStubReference(
            assemblyName,
            source,
            [Il2CppInteropRuntimeReference.Value, UnityEngineIl2CppReference.Value],
            metadataOnly);
    }

    public const string CoexistenceModeGlobalOptionKey = "build_property.SptIl2CppDoctorCoexistenceMode";

    public const string UpstreamGameClassAttributesStubSource = """
        // <auto-generated/>
        #nullable enable

        namespace Microsoft.CodeAnalysis
        {
            internal sealed partial class EmbeddedAttribute : global::System.Attribute
            {
            }
        }

        namespace SPTushonka.GameClasses
        {
            [global::Microsoft.CodeAnalysis.Embedded]
            [global::System.AttributeUsage(global::System.AttributeTargets.Class, Inherited = false)]
            internal sealed class GameClassAttribute : global::System.Attribute;

            [global::Microsoft.CodeAnalysis.Embedded]
            [global::System.AttributeUsage(global::System.AttributeTargets.Property)]
            internal sealed class GameFieldAttribute(string? name = null) : global::System.Attribute
            {
                public string? Name { get; } = name;
            }

            [global::Microsoft.CodeAnalysis.Embedded]
            [global::System.AttributeUsage(global::System.AttributeTargets.Property)]
            internal sealed class GameComponentAttribute(string? name = null) : global::System.Attribute
            {
                public string? Name { get; } = name;
            }
        }
        """;

    public static IReadOnlyDictionary<string, string> CreateCoexistenceGlobalOptions(string mode) =>
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [CoexistenceModeGlobalOptionKey] = mode,
        };

    public static AnalyzerOptions CreateAnalyzerOptions(IReadOnlyDictionary<string, string>? globalOptions = null)
    {
        return globalOptions is null
            ? new AnalyzerOptions([])
            : new AnalyzerOptions([], new DictionaryAnalyzerConfigOptionsProvider(globalOptions));
    }

    public static async Task<ImmutableArray<Diagnostic>> RunAnalyzersAsync(
        CSharpCompilation compilation,
        ImmutableArray<DiagnosticAnalyzer> analyzers,
        bool reportSuppressedDiagnostics = false,
        IReadOnlyDictionary<string, string>? globalOptions = null)
    {
        Exception? analyzerException = null;
        var withAnalyzers = compilation.WithAnalyzers(
            analyzers,
            new CompilationWithAnalyzersOptions(
                options: CreateAnalyzerOptions(globalOptions),
                onAnalyzerException: (ex, _, _) => analyzerException ??= ex,
                concurrentAnalysis: true,
                logAnalyzerExecutionTime: false,
                reportSuppressedDiagnostics: reportSuppressedDiagnostics));

        var diagnostics = await withAnalyzers.GetAnalyzerDiagnosticsAsync().ConfigureAwait(false);
        if (analyzerException is not null)
        {
            throw new InvalidOperationException("Analyzer threw an unhandled exception during analysis.", analyzerException);
        }

        return diagnostics;
    }

    private sealed class DictionaryAnalyzerConfigOptionsProvider : AnalyzerConfigOptionsProvider
    {
        private readonly AnalyzerConfigOptions _globalOptions;

        public DictionaryAnalyzerConfigOptionsProvider(IReadOnlyDictionary<string, string> globalOptions)
        {
            _globalOptions = new DictionaryAnalyzerConfigOptions(globalOptions);
        }

        public override AnalyzerConfigOptions GlobalOptions => _globalOptions;

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => DictionaryAnalyzerConfigOptions.Empty;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => DictionaryAnalyzerConfigOptions.Empty;
    }

    private sealed class DictionaryAnalyzerConfigOptions : AnalyzerConfigOptions
    {
        public static readonly DictionaryAnalyzerConfigOptions Empty = new(new Dictionary<string, string>(KeyComparer));

        private readonly Dictionary<string, string> _values;

        public DictionaryAnalyzerConfigOptions(IReadOnlyDictionary<string, string> values)
        {
            _values = new Dictionary<string, string>(KeyComparer);
            foreach (var kvp in values)
            {
                _values[kvp.Key] = kvp.Value;
            }
        }

        public override IEnumerable<string> Keys => _values.Keys;

        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) =>
            _values.TryGetValue(key, out value);
    }

    private static PortableExecutableReference CompileStubReference(
        string assemblyName,
        string source,
        IEnumerable<MetadataReference>? extraRefs = null,
        bool metadataOnly = false)
    {
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview));
        var refs = new List<MetadataReference>(CoreBclReferences.Value);
        if (extraRefs is not null)
        {
            refs.AddRange(extraRefs);
        }

        var compilation = CSharpCompilation.Create(
            assemblyName: assemblyName,
            syntaxTrees: [tree],
            references: refs,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var ms = new MemoryStream();
        var emitOptions = metadataOnly
            ? new Microsoft.CodeAnalysis.Emit.EmitOptions(metadataOnly: true, includePrivateMembers: false)
            : null;
        var emit = compilation.Emit(ms, options: emitOptions);
        if (!emit.Success)
        {
            var errors = string.Join(Environment.NewLine, emit.Diagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error));
            throw new InvalidOperationException($"Failed to compile stub '{assemblyName}':{Environment.NewLine}{errors}");
        }

        return MetadataReference.CreateFromImage(ms.ToArray());
    }

    /// <summary>
    /// Replicates BepInEx.Analyzers BepInEx002 ("Class with BepInPlugin attribute must inherit from BaseUnityPlugin").
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class UpstreamBepInEx002StubAnalyzer : DiagnosticAnalyzer
    {
        public static readonly DiagnosticDescriptor Rule = new(
            id: "BepInEx002",
            title: "Class with BepInPlugin attribute must inherit from BaseUnityPlugin",
            messageFormat: "Class '{0}' has BepInPlugin attribute but does not inherit from BaseUnityPlugin",
            category: "BepInEx",
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true);

        private readonly bool _reportOnAttributeSyntax;

        public UpstreamBepInEx002StubAnalyzer(bool reportOnAttributeSyntax = false)
        {
            _reportOnAttributeSyntax = reportOnAttributeSyntax;
        }

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterSymbolAction(AnalyzeNamedType, SymbolKind.NamedType);
        }

        private void AnalyzeNamedType(SymbolAnalysisContext context)
        {
            if (context.Symbol is not INamedTypeSymbol namedType || namedType.TypeKind != TypeKind.Class)
            {
                return;
            }

            AttributeData? pluginAttr = null;
            foreach (var attr in namedType.GetAttributes())
            {
                if (attr.AttributeClass?.Name == "BepInPlugin" &&
                    attr.AttributeClass.ContainingNamespace?.ToDisplayString() == "BepInEx")
                {
                    pluginAttr = attr;
                    break;
                }
            }

            if (pluginAttr is null)
            {
                return;
            }

            for (var cur = namedType.BaseType; cur is not null; cur = cur.BaseType)
            {
                if (cur.Name == "BaseUnityPlugin" && cur.ContainingNamespace?.ToDisplayString() == "BepInEx")
                {
                    return;
                }
            }

            var location = _reportOnAttributeSyntax && pluginAttr.ApplicationSyntaxReference is not null
                ? pluginAttr.ApplicationSyntaxReference.GetSyntax(context.CancellationToken).GetLocation()
                : namedType.Locations[0];
            context.ReportDiagnostic(Diagnostic.Create(Rule, location, namedType.Name));
        }
    }

    /// <summary>
    /// Replicates Roslyn IDE0051 ("Private member is unused") on unreferenced private methods and fields.
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class UpstreamIde0051StubAnalyzer : DiagnosticAnalyzer
    {
        public static readonly DiagnosticDescriptor Rule = new(
            id: "IDE0051",
            title: "Remove unused private members",
            messageFormat: "Private member '{0}' is unused",
            category: "Style",
            defaultSeverity: DiagnosticSeverity.Info,
            isEnabledByDefault: true);

        private readonly bool _reportOnFullDeclarationSyntax;

        public UpstreamIde0051StubAnalyzer(bool reportOnFullDeclarationSyntax = false)
        {
            _reportOnFullDeclarationSyntax = reportOnFullDeclarationSyntax;
        }

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterSyntaxNodeAction(AnalyzeMethod, SyntaxKind.MethodDeclaration);
            context.RegisterSyntaxNodeAction(AnalyzeField, SyntaxKind.FieldDeclaration);
            context.RegisterSyntaxNodeAction(AnalyzeLocalFunction, SyntaxKind.LocalFunctionStatement);
        }

        private void AnalyzeMethod(SyntaxNodeAnalysisContext context)
        {
            var decl = (MethodDeclarationSyntax)context.Node;
            var symbol = context.SemanticModel.GetDeclaredSymbol(decl, context.CancellationToken);
            if (symbol is null || symbol.DeclaredAccessibility != Accessibility.Private)
            {
                return;
            }

            if (IsReferencedAnywhereInTree(decl.SyntaxTree, symbol, context.SemanticModel, context.CancellationToken))
            {
                return;
            }

            var location = _reportOnFullDeclarationSyntax ? decl.GetLocation() : decl.Identifier.GetLocation();
            context.ReportDiagnostic(Diagnostic.Create(Rule, location, $"{symbol.ContainingType.Name}.{symbol.Name}"));
        }

        private static void AnalyzeField(SyntaxNodeAnalysisContext context)
        {
            var fieldDecl = (FieldDeclarationSyntax)context.Node;
            foreach (var variable in fieldDecl.Declaration.Variables)
            {
                var symbol = context.SemanticModel.GetDeclaredSymbol(variable, context.CancellationToken);
                if (symbol is null || symbol.DeclaredAccessibility != Accessibility.Private)
                {
                    continue;
                }

                if (!IsReferencedAnywhereInTree(fieldDecl.SyntaxTree, symbol, context.SemanticModel, context.CancellationToken))
                {
                    context.ReportDiagnostic(Diagnostic.Create(Rule, variable.Identifier.GetLocation(), $"{symbol.ContainingType.Name}.{symbol.Name}"));
                }
            }
        }

        private static void AnalyzeLocalFunction(SyntaxNodeAnalysisContext context)
        {
            var localDecl = (LocalFunctionStatementSyntax)context.Node;
            var symbol = context.SemanticModel.GetDeclaredSymbol(localDecl, context.CancellationToken);
            if (symbol is null)
            {
                return;
            }

            if (!IsReferencedAnywhereInTree(localDecl.SyntaxTree, symbol, context.SemanticModel, context.CancellationToken))
            {
                context.ReportDiagnostic(Diagnostic.Create(Rule, localDecl.Identifier.GetLocation(), symbol.Name));
            }
        }

        private static bool IsReferencedAnywhereInTree(
            SyntaxTree tree,
            ISymbol target,
            SemanticModel semanticModel,
            CancellationToken cancellationToken)
        {
            var root = tree.GetRoot(cancellationToken);
            foreach (var id in root.DescendantNodes().OfType<IdentifierNameSyntax>())
            {
                var info = semanticModel.GetSymbolInfo(id, cancellationToken);
                if (SymbolEqualityComparer.Default.Equals(info.Symbol, target) ||
                    info.CandidateSymbols.Any(c => SymbolEqualityComparer.Default.Equals(c, target)))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
