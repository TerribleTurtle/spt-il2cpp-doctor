using System.Globalization;
using Microsoft.CodeAnalysis;
using SptIl2CppDoctor.Analyzers.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Analyzers.Tests;

public sealed class GreenfieldSpt5AnalyzersTests
{
    private const string SyntheticJsonAndThreadingStubSource = """
        using System;
        using Il2CppInterop.Runtime.InteropTypes;

        namespace SPTushonka.Reflection.Il2Cpp
        {
            public static class MainThread
            {
                public static Il2CppThreadScope AttachToIl2Cpp() => default;

                public readonly struct Il2CppThreadScope : IDisposable
                {
                    public void Dispose() { }
                }
            }
        }

        namespace UnityEngine
        {
            public struct Vector3
            {
                public float x;
                public float y;
                public float z;
            }
        }

        namespace EFT
        {
            public class RaidSettings : Il2CppSystem.Object
            {
                private static readonly IntPtr NativeMethodInfoPtr_Ctor = new IntPtr(1);
                public RaidSettings(IntPtr ptr) : base(ptr) { }
                public RaidSettings() : base(IntPtr.Zero) { _ = NativeMethodInfoPtr_Ctor; }
            }

            public class Player : UnityEngine.MonoBehaviour
            {
                public Player(IntPtr ptr) : base(ptr) { }
            }

            public sealed class MongoID : Il2CppSystem.ValueType
            {
                public MongoID(IntPtr ptr) : base(ptr) { }
            }

            public static class JsonExtensions
            {
                public static string ToJson(object value) => "{}";
                public static T ParseJsonTo<T>(string json) => default!;
            }
        }
        """;

    private const string ManagedNewtonsoftStubSource = """
        using System;

        namespace Newtonsoft.Json
        {
            public enum Formatting
            {
                None = 0,
                Indented = 1,
            }

            public abstract class JsonConverter { }

            public sealed class JsonSerializerSettings { }

            public sealed class JsonSerializer { }

            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface | AttributeTargets.Enum | AttributeTargets.Field | AttributeTargets.Property, Inherited = true)]
            public sealed class JsonConverterAttribute : Attribute
            {
                public JsonConverterAttribute(Type converterType) => ConverterType = converterType;
                public Type ConverterType { get; }
            }

            public static class JsonConvert
            {
                public static string SerializeObject(object? value) => "{}";
                public static string SerializeObject(object? value, Formatting formatting) => "{}";
                public static string SerializeObject(object? value, params JsonConverter[] converters) => "{}";
                public static string SerializeObject(object? value, Formatting formatting, params JsonConverter[] converters) => "{}";
                public static string SerializeObject(object? value, JsonSerializerSettings? settings) => "{}";
                public static string SerializeObject(object? value, Type? type, JsonSerializerSettings? settings) => "{}";
                public static T? DeserializeObject<T>(string value) => default;
                public static T? DeserializeObject<T>(string value, params JsonConverter[] converters) => default;
                public static T? DeserializeObject<T>(string value, JsonSerializerSettings? settings) => default;
                public static object? DeserializeObject(string value, Type type) => null;
                public static object? DeserializeObject(string value, Type type, JsonSerializerSettings? settings) => null;
                public static void PopulateObject(string value, object target) { }
                public static void PopulateObject(string value, object target, JsonSerializerSettings? settings) { }
            }

            namespace Linq
            {
                public abstract class JToken
                {
                    public static JToken FromObject(object o) => null!;
                    public static JToken FromObject(object o, JsonSerializer jsonSerializer) => null!;
                    public T? ToObject<T>() => default;
                    public T? ToObject<T>(JsonSerializer jsonSerializer) => default;
                    public object? ToObject(Type objectType) => null;
                    public object? ToObject(Type objectType, JsonSerializer jsonSerializer) => null;
                }

                public sealed class JObject : JToken
                {
                    public new static JObject FromObject(object o) => null!;
                    public new static JObject FromObject(object o, JsonSerializer jsonSerializer) => null!;
                }
            }
        }
        """;

    private const string NativeIl2CppNewtonsoftStubSource = """
        using System;
        using Il2CppInterop.Runtime.InteropTypes;
        using Il2CppInterop.Runtime.InteropTypes.Arrays;

        namespace Newtonsoft.Json
        {
            public enum Formatting
            {
                None = 0,
                Indented = 1,
            }

            public class JsonConverter : Il2CppSystem.Object
            {
                public JsonConverter(IntPtr ptr) : base(ptr) { }
            }

            public class JsonSerializerSettings : Il2CppSystem.Object
            {
                public JsonSerializerSettings(IntPtr ptr) : base(ptr) { }
            }

            public class JsonConvert : Il2CppSystem.Object
            {
                private static readonly IntPtr NativeMethodInfoPtr_SerializeObject_Public_Static_String_Object_0 = new IntPtr(1);
                public JsonConvert(IntPtr ptr) : base(ptr) { }
                public static string SerializeObject(Il2CppSystem.Object value) { _ = NativeMethodInfoPtr_SerializeObject_Public_Static_String_Object_0; return "{}"; }
                public static T DeserializeObject<T>(string value) => default!;
                public static void PopulateObject(string value, Il2CppSystem.Object target) { }
            }

            namespace Linq
            {
                public class JToken : Il2CppSystem.Object
                {
                    public JToken(IntPtr ptr) : base(ptr) { }
                    public T ToObject<T>() => default!;
                }

                public class JObject : JToken
                {
                    public JObject(IntPtr ptr) : base(ptr) { }
                    public static JObject FromObject(Il2CppSystem.Object o) => new JObject(IntPtr.Zero);
                }
            }
        }
        """;

    private const string Il2CppPrefixedNewtonsoftStubSource = """
        using System;

        namespace Il2CppNewtonsoft.Json
        {
            public static class JsonConvert
            {
                public static string SerializeObject(object? value) => "{}";
                public static T? DeserializeObject<T>(string value) => default;
            }
        }
        """;

    private static readonly Lazy<PortableExecutableReference> SharedStubRef = new(() =>
        AnalyzerTestHarness.CompileInteropStubReference("Wave11Stubs", SyntheticJsonAndThreadingStubSource));

    private static readonly Lazy<PortableExecutableReference> ManagedNewtonsoftRef = new(() =>
        AnalyzerTestHarness.CompileInteropStubReference("ManagedNewtonsoft.Json", ManagedNewtonsoftStubSource));

    private static readonly Lazy<PortableExecutableReference> NativeIl2CppNewtonsoftRef = new(() =>
        AnalyzerTestHarness.CompileInteropStubReference("InteropNewtonsoft.Json", NativeIl2CppNewtonsoftStubSource));

    private static readonly Lazy<PortableExecutableReference> Il2CppPrefixedNewtonsoftRef = new(() =>
        AnalyzerTestHarness.CompileInteropStubReference("Il2CppNewtonsoft.Json", Il2CppPrefixedNewtonsoftStubSource));

    // =========================================================================
    // SPTIL018 — ManagedJsonOnIl2CppAnalyzer
    // =========================================================================

    [Fact]
    public async Task Sptil018_FlagsSystemTextJsonOnIl2CppTypesAndCollections_WithoutCustomOptions()
    {
        const string source = """
            using System;
            using System.Collections.Generic;
            using System.IO;
            using System.Text.Json;
            using System.Threading.Tasks;
            using EFT;
            using Il2CppInterop.Runtime.InteropTypes;

            namespace SampleMod;

            public static class BadSystemTextJsonUsage
            {
                public static void DirectAndCollections(
                    Player player,
                    MongoID mongoId,
                    Player[] array,
                    List<Player> list,
                    IEnumerable<Player> seq,
                    Dictionary<string, Player> map,
                    Il2CppSystem.Collections.Generic.List<int> il2cppList,
                    string json,
                    Stream stream)
                {
                    _ = JsonSerializer.Serialize(player);                                         // 1
                    _ = JsonSerializer.Serialize(mongoId);                                        // 2
                    _ = JsonSerializer.Serialize(array);                                          // 3
                    _ = JsonSerializer.Serialize(list);                                           // 4
                    _ = JsonSerializer.Serialize(seq);                                            // 5
                    _ = JsonSerializer.Serialize(map);                                            // 6
                    _ = JsonSerializer.Serialize(il2cppList);                                     // 7
                    _ = JsonSerializer.Serialize(player, (JsonSerializerOptions?)null);           // 8 (explicit null options)
                    _ = JsonSerializer.Serialize(player, typeof(Player));                         // 9 (non-generic with Type)
                    _ = JsonSerializer.Serialize<object>(player);                                 // 10 (implicit upcast to object)
                    _ = JsonSerializer.SerializeToUtf8Bytes(player);                              // 11
                    _ = JsonSerializer.SerializeToElement(player);                                // 12
                    _ = JsonSerializer.Deserialize<Player>(json);                                 // 13
                    _ = JsonSerializer.Deserialize(json, typeof(RaidSettings));                   // 14
                    _ = JsonSerializer.Deserialize<List<Player>>(json);                           // 15
                    _ = JsonSerializer.Deserialize<IIl2CppObjectBase>(json);                      // 16
                    _ = JsonSerializer.SerializeAsync(stream, player);                            // 17
                    _ = JsonSerializer.DeserializeAsync<Player>(stream);                          // 18
                }

                public static string ConstrainedGeneric<T>(T value) where T : Il2CppObjectBase =>
                    JsonSerializer.Serialize(value);                                              // 19
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SharedStubRef.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ManagedJsonOnIl2CppAnalyzer()]);

        Assert.Equal(19, diagnostics.Length);
        Assert.All(diagnostics, static d =>
        {
            Assert.Equal("SPTIL018", d.Id);
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.Contains("JsonSerializer", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task Sptil018_FlagsManagedNewtonsoftJsonOnIl2CppTypesAndCollections_WithoutCustomSettings()
    {
        const string source = """
            using System.Collections.Generic;
            using EFT;
            using Newtonsoft.Json;
            using Newtonsoft.Json.Linq;

            namespace SampleMod;

            public static class BadManagedNewtonsoftUsage
            {
                public static void Calls(RaidSettings raidSettings, List<Player> players, string json, JToken token)
                {
                    _ = JsonConvert.SerializeObject(raidSettings);                        // 1
                    _ = JsonConvert.SerializeObject(raidSettings, Formatting.Indented);   // 2
                    _ = JsonConvert.SerializeObject(players);                             // 3
                    _ = JsonConvert.SerializeObject(raidSettings, (JsonSerializerSettings?)null); // 4
                    _ = JsonConvert.DeserializeObject<RaidSettings>(json);                // 5
                    _ = JsonConvert.DeserializeObject(json, typeof(Player));              // 6
                    JsonConvert.PopulateObject(json, raidSettings);                       // 7
                    _ = JObject.FromObject(raidSettings);                                 // 8
                    _ = JToken.FromObject(raidSettings);                                  // 9
                    _ = token.ToObject<RaidSettings>();                                   // 10
                    _ = token.ToObject(typeof(Player));                                   // 11
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SharedStubRef.Value, ManagedNewtonsoftRef.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ManagedJsonOnIl2CppAnalyzer()]);

        Assert.Equal(11, diagnostics.Length);
        Assert.All(diagnostics, static d =>
        {
            Assert.Equal("SPTIL018", d.Id);
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        });
    }

    [Fact]
    public async Task Sptil018_SkipsDtosBlittablesCustomOptionsConvertersEftJsonExtensionsAndCustomWrappers()
    {
        const string source = """
            using System;
            using System.Collections.Generic;
            using System.Text.Json;
            using System.Text.Json.Serialization;
            using System.Text.Json.Serialization.Metadata;
            using EFT;
            using Newtonsoft.Json;
            using Newtonsoft.Json.Linq;
            using UnityEngine;

            namespace SampleMod;

            public sealed class PlainDto
            {
                public string Name { get; set; } = "";
                public int Count { get; set; }
            }

            public sealed class CustomStjConverter : System.Text.Json.Serialization.JsonConverter<ConverterDecoratedIl2Cpp>
            {
                public override ConverterDecoratedIl2Cpp? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => null;
                public override void Write(Utf8JsonWriter writer, ConverterDecoratedIl2Cpp value, JsonSerializerOptions options) { }
            }

            public sealed class CustomNewtonsoftConverter : Newtonsoft.Json.JsonConverter { }

            [System.Text.Json.Serialization.JsonConverter(typeof(CustomStjConverter))]
            [Newtonsoft.Json.JsonConverter(typeof(CustomNewtonsoftConverter))]
            public sealed class ConverterDecoratedIl2Cpp : Il2CppSystem.Object
            {
                public ConverterDecoratedIl2Cpp(IntPtr ptr) : base(ptr) { }
            }

            public static class JsonSerializer
            {
                public static string Serialize<T>(T value) => "{}";
            }

            public static class JsonConvert
            {
                public static string SerializeObject(object? value) => "{}";
            }

            public static class SafeJsonPatterns
            {
                private static readonly JsonSerializerOptions CustomOptions = new();
                private static readonly JsonSerializerSettings CustomSettings = new();
                private static readonly Newtonsoft.Json.JsonSerializer CustomSerializer = new();

                public static void SafeCalls(
                    RaidSettings raidSettings,
                    Player player,
                    Vector3 vec,
                    PlainDto dto,
                    List<PlainDto> dtoList,
                    Dictionary<string, int> dict,
                    ConverterDecoratedIl2Cpp decorated,
                    List<ConverterDecoratedIl2Cpp> decoratedList,
                    JsonTypeInfo<Player> typeInfo,
                    JToken token,
                    string json)
                {
                    // Plain DTOs and blittable structs
                    _ = System.Text.Json.JsonSerializer.Serialize(dto);
                    _ = System.Text.Json.JsonSerializer.Serialize(dtoList);
                    _ = System.Text.Json.JsonSerializer.Serialize(dict);
                    _ = System.Text.Json.JsonSerializer.Serialize(vec);
                    _ = System.Text.Json.JsonSerializer.Deserialize<PlainDto>(json);
                    _ = System.Text.Json.JsonSerializer.Deserialize<Vector3>(json);
                    _ = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json);
                    _ = Newtonsoft.Json.JsonConvert.SerializeObject(dto);
                    _ = Newtonsoft.Json.JsonConvert.SerializeObject(vec);
                    _ = Newtonsoft.Json.JsonConvert.DeserializeObject<PlainDto>(json);

                    // Explicit custom options / JsonTypeInfo / settings / converters / serializer
                    _ = System.Text.Json.JsonSerializer.Serialize(player, CustomOptions);
                    _ = System.Text.Json.JsonSerializer.Deserialize<Player>(json, CustomOptions);
                    _ = System.Text.Json.JsonSerializer.Serialize(player, typeInfo);
                    _ = System.Text.Json.JsonSerializer.Deserialize(json, typeInfo);
                    _ = Newtonsoft.Json.JsonConvert.SerializeObject(raidSettings, CustomSettings);
                    _ = Newtonsoft.Json.JsonConvert.SerializeObject(raidSettings, new CustomNewtonsoftConverter());
                    _ = Newtonsoft.Json.JsonConvert.DeserializeObject<RaidSettings>(json, CustomSettings);
                    _ = Newtonsoft.Json.JsonConvert.DeserializeObject<RaidSettings>(json, new CustomNewtonsoftConverter());
                    Newtonsoft.Json.JsonConvert.PopulateObject(json, raidSettings, CustomSettings);
                    _ = JObject.FromObject(raidSettings, CustomSerializer);
                    _ = token.ToObject<RaidSettings>(CustomSerializer);

                    // [JsonConverter]-decorated IL2CPP types
                    _ = System.Text.Json.JsonSerializer.Serialize(decorated);
                    _ = System.Text.Json.JsonSerializer.Serialize(decoratedList);
                    _ = Newtonsoft.Json.JsonConvert.SerializeObject(decorated);
                    _ = Newtonsoft.Json.JsonConvert.DeserializeObject<ConverterDecoratedIl2Cpp>(json);

                    // EFT native JsonExtensions and custom mod wrappers with matching class names
                    _ = JsonExtensions.ToJson(raidSettings);
                    _ = JsonExtensions.ParseJsonTo<RaidSettings>(json);
                    _ = SampleMod.JsonSerializer.Serialize(player);
                    _ = SampleMod.JsonConvert.SerializeObject(raidSettings);
                }

                public static string UnconstrainedGeneric<T>(T value) =>
                    System.Text.Json.JsonSerializer.Serialize(value);
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SharedStubRef.Value, ManagedNewtonsoftRef.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ManagedJsonOnIl2CppAnalyzer()]);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Sptil018_SkipsIl2CppInterop1622BlittableStructsWithInterfaces_WhileFlaggingIl2CppInterfaces()
    {
        const string interop1622StubSource = """
            using System;
            using Il2CppInterop.Runtime.InteropTypes;

            namespace Il2CppSystem
            {
                public interface IEquatable<T> : IIl2CppObjectBase
                {
                    bool Equals(T other);
                }

                public interface IFormattable : IIl2CppObjectBase { }
            }

            namespace EFT.InventoryLogic
            {
                public interface IContainerResizeResult : IIl2CppObjectBase { }

                public struct NoContainerResizeResult : IContainerResizeResult
                {
                    public int Code;
                }
            }

            namespace UnityEngine
            {
                public struct Vector3With1622Interfaces : Il2CppSystem.IEquatable<Vector3With1622Interfaces>, Il2CppSystem.IFormattable
                {
                    public float x;
                    public float y;
                    public float z;

                    public bool Equals(Vector3With1622Interfaces other) => x == other.x && y == other.y && z == other.z;
                }
            }
            """;

        var stub1622Ref = AnalyzerTestHarness.CompileInteropStubReference("Interop1622BlittableStubs", interop1622StubSource);

        const string source = """
            using System.Collections.Generic;
            using System.Text.Json;
            using EFT.InventoryLogic;
            using Newtonsoft.Json;
            using UnityEngine;

            namespace SampleMod;

            public static class Interop1622JsonUsage
            {
                public static void SafeBlittableCalls(
                    Vector3With1622Interfaces vec,
                    List<Vector3With1622Interfaces> vecList,
                    NoContainerResizeResult resizeStruct,
                    string json)
                {
                    _ = System.Text.Json.JsonSerializer.Serialize(vec);
                    _ = System.Text.Json.JsonSerializer.Deserialize<Vector3With1622Interfaces>(json);
                    _ = System.Text.Json.JsonSerializer.Serialize(vecList);
                    _ = Newtonsoft.Json.JsonConvert.SerializeObject(vec);
                    _ = Newtonsoft.Json.JsonConvert.SerializeObject(resizeStruct);
                    _ = Newtonsoft.Json.JsonConvert.DeserializeObject<NoContainerResizeResult>(json);
                }

                public static string SafeValueTypeGeneric<T>(T value)
                    where T : struct, Il2CppSystem.IEquatable<T> =>
                    System.Text.Json.JsonSerializer.Serialize(value);

                public static void UnsafeInterfaceCalls(IContainerResizeResult iface, string json)
                {
                    _ = System.Text.Json.JsonSerializer.Serialize(iface);
                    _ = System.Text.Json.JsonSerializer.Deserialize<IContainerResizeResult>(json);
                    _ = Newtonsoft.Json.JsonConvert.SerializeObject(iface);
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SharedStubRef.Value, ManagedNewtonsoftRef.Value, stub1622Ref]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ManagedJsonOnIl2CppAnalyzer()]);

        Assert.Equal(3, diagnostics.Length);
        Assert.All(diagnostics, static d =>
        {
            Assert.Equal("SPTIL018", d.Id);
            Assert.Contains("IContainerResizeResult", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task Sptil018_SkipsNativeIl2CppNewtonsoftAndIl2CppPrefixedNewtonsoft()
    {
        const string nativeInteropSource = """
            using EFT;
            using Newtonsoft.Json;
            using Newtonsoft.Json.Linq;

            namespace SampleMod;

            public static class NativeInteropNewtonsoftCalls
            {
                public static void SafeNativeCalls(RaidSettings raidSettings, string json, JToken token)
                {
                    _ = JsonConvert.SerializeObject(raidSettings);
                    _ = JsonConvert.DeserializeObject<RaidSettings>(json);
                    JsonConvert.PopulateObject(json, raidSettings);
                    _ = JObject.FromObject(raidSettings);
                    _ = token.ToObject<RaidSettings>();
                }
            }
            """;

        var nativeCompilation = AnalyzerTestHarness.CreateModCompilation(
            nativeInteropSource,
            includeBepInExIl2Cpp: true,
            extraReferences: [SharedStubRef.Value, NativeIl2CppNewtonsoftRef.Value]);

        var nativeDiagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            nativeCompilation,
            [new ManagedJsonOnIl2CppAnalyzer()]);
        Assert.Empty(nativeDiagnostics);

        const string prefixedSource = """
            using EFT;
            using Il2CppNewtonsoft.Json;

            namespace SampleMod;

            public static class PrefixedIl2CppNewtonsoftCalls
            {
                public static void SafePrefixedCalls(RaidSettings raidSettings, string json)
                {
                    _ = JsonConvert.SerializeObject(raidSettings);
                    _ = JsonConvert.DeserializeObject<RaidSettings>(json);
                }
            }
            """;

        var prefixedCompilation = AnalyzerTestHarness.CreateModCompilation(
            prefixedSource,
            includeBepInExIl2Cpp: true,
            extraReferences: [SharedStubRef.Value, Il2CppPrefixedNewtonsoftRef.Value]);

        var prefixedDiagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            prefixedCompilation,
            [new ManagedJsonOnIl2CppAnalyzer()]);
        Assert.Empty(prefixedDiagnostics);
    }

    [Fact]
    public async Task Sptil018_IsSelfGatedWhenBepInExIl2CppIsNotReferenced()
    {
        const string source = """
            using System.Text.Json;
            using EFT;

            namespace SampleMod;

            public static class NonIl2CppProject
            {
                public static string Run(Player player) => JsonSerializer.Serialize(player);
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: false,
            extraReferences: [SharedStubRef.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ManagedJsonOnIl2CppAnalyzer()]);

        Assert.Empty(diagnostics);
    }

    // =========================================================================
    // SPTIL019 — Il2CppThreadScopeAnalyzer
    // =========================================================================

    [Fact]
    public async Task Sptil019_FlagsDiscardedAndUndisposedUnreturnedAttachToIl2CppScopes()
    {
        const string source = """
            using System;
            using System.Threading.Tasks;
            using SPTushonka.Reflection.Il2Cpp;

            namespace SampleMod;

            public static class BadAttachPatterns
            {
                public static void BareStatement()
                {
                    MainThread.AttachToIl2Cpp();                  // 1
                }

                public static void ExplicitDiscard()
                {
                    _ = MainThread.AttachToIl2Cpp();              // 2
                }

                public static void VoidLambdaAndTaskRun()
                {
                    Action a = () => MainThread.AttachToIl2Cpp(); // 3
                    _ = Task.Run(() =>
                    {
                        MainThread.AttachToIl2Cpp();              // 4
                    });
                    a();
                }

                public static void UndisposedLocal()
                {
                    var scope = MainThread.AttachToIl2Cpp();      // 5
                    _ = scope.ToString();
                }

                public static void ReassignedUndisposedLocal()
                {
                    MainThread.Il2CppThreadScope scope;
                    scope = MainThread.AttachToIl2Cpp();          // 6
                    _ = scope;
                }

                public static void AliasedUndisposedLocal()
                {
                    var scope1 = MainThread.AttachToIl2Cpp();     // 7
                    var scope2 = scope1;
                    _ = scope2;
                }

                public static void ConditionalUndisposedLocal(bool flag)
                {
                    var scope = flag ? MainThread.AttachToIl2Cpp() : default; // 8
                    _ = scope;
                }

                public static void PatternMatchedButUndisposed(bool flag)
                {
                    MainThread.Il2CppThreadScope? scope = flag ? MainThread.AttachToIl2Cpp() : null; // 9
                    if (scope is { } attached)
                    {
                        _ = attached.ToString();
                    }
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SharedStubRef.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppThreadScopeAnalyzer()]);

        Assert.Equal(9, diagnostics.Length);
        Assert.All(diagnostics, static d =>
        {
            Assert.Equal("SPTIL019", d.Id);
            Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
            Assert.Contains("AttachToIl2Cpp", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task Sptil019_AllowsUsingExplicitDisposeReturnedAndOwnershipTransferredScopes()
    {
        const string source = """
            using System;
            using System.Collections.Generic;
            using SPTushonka.Reflection.Il2Cpp;

            namespace SampleMod;

            public sealed class GoodAttachPatterns
            {
                private MainThread.Il2CppThreadScope _fieldScope;

                public void UsingDeclaration()
                {
                    using var scope = MainThread.AttachToIl2Cpp();
                }

                public void UsingInterfaceDeclaration()
                {
                    using IDisposable scope = MainThread.AttachToIl2Cpp();
                }

                public void UsingStatementBare()
                {
                    using (MainThread.AttachToIl2Cpp())
                    {
                    }
                }

                public void UsingStatementVar()
                {
                    using (var scope = MainThread.AttachToIl2Cpp())
                    {
                    }
                }

                public void UsingConditional(bool flag)
                {
                    using var scope = flag ? MainThread.AttachToIl2Cpp() : default;
                }

                public void ExistingLocalInUsing()
                {
                    var scope = MainThread.AttachToIl2Cpp();
                    using (scope)
                    {
                    }
                }

                public void ExplicitDisposeInTryFinally()
                {
                    var scope = MainThread.AttachToIl2Cpp();
                    try
                    {
                    }
                    finally
                    {
                        scope.Dispose();
                    }
                }

                public void ExplicitInterfaceDispose()
                {
                    var scope = MainThread.AttachToIl2Cpp();
                    ((IDisposable)scope).Dispose();
                }

                public void NullableExplicitDispose()
                {
                    MainThread.Il2CppThreadScope? scope = MainThread.AttachToIl2Cpp();
                    scope?.Dispose();
                }

                public void AliasedLocalDisposed()
                {
                    var a = MainThread.AttachToIl2Cpp();
                    var b = a;
                    b.Dispose();
                }

                public void InlineDispose()
                {
                    MainThread.AttachToIl2Cpp().Dispose();
                }

                public MainThread.Il2CppThreadScope ReturnDirectly() => MainThread.AttachToIl2Cpp();

                public IDisposable ReturnBoxed()
                {
                    return MainThread.AttachToIl2Cpp();
                }

                public MainThread.Il2CppThreadScope ReturnLocal()
                {
                    var scope = MainThread.AttachToIl2Cpp();
                    return scope;
                }

                public Func<IDisposable> ReturnFromLambda() => () => MainThread.AttachToIl2Cpp();

                public (MainThread.Il2CppThreadScope Scope, int Code) ReturnInTuple() =>
                    (MainThread.AttachToIl2Cpp(), 1);

                public void StoreInFieldAndOutParam(List<IDisposable> bag, out MainThread.Il2CppThreadScope outScope)
                {
                    _fieldScope = MainThread.AttachToIl2Cpp();
                    bag.Add(MainThread.AttachToIl2Cpp());
                    var tracked = MainThread.AttachToIl2Cpp();
                    bag.Add(tracked);
                    outScope = MainThread.AttachToIl2Cpp();
                    _ = _fieldScope;
                }

                public MainThread.Il2CppThreadScope AssignmentExpressionConsumers()
                {
                    MainThread.Il2CppThreadScope reused;
                    using (reused = MainThread.AttachToIl2Cpp())
                    {
                    }

                    using (_ = MainThread.AttachToIl2Cpp())
                    {
                    }

                    var a = MainThread.AttachToIl2Cpp();
                    MainThread.Il2CppThreadScope b;
                    using (b = a)
                    {
                    }

                    var c = MainThread.AttachToIl2Cpp();
                    using (_ = c)
                    {
                    }

                    return reused = MainThread.AttachToIl2Cpp();
                }

                public void PatternMatchedDisposal(bool flag)
                {
                    MainThread.Il2CppThreadScope? nullableScope = flag ? MainThread.AttachToIl2Cpp() : null;
                    if (nullableScope is { } attached)
                    {
                        attached.Dispose();
                    }

                    MainThread.Il2CppThreadScope? ifaceScope = flag ? MainThread.AttachToIl2Cpp() : null;
                    if (ifaceScope is IDisposable disposable)
                    {
                        disposable.Dispose();
                    }

                    if (MainThread.AttachToIl2Cpp() is IDisposable directDisposable)
                    {
                        directDisposable.Dispose();
                    }

                    IDisposable? lazy = null;
                    lazy ??= MainThread.AttachToIl2Cpp();
                    lazy.Dispose();
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [SharedStubRef.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppThreadScopeAnalyzer()]);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Sptil019_IsSelfGatedWhenBepInExIl2CppIsNotReferenced()
    {
        const string source = """
            using SPTushonka.Reflection.Il2Cpp;

            namespace SampleMod;

            public static class NonIl2CppProject
            {
                public static void Run() => MainThread.AttachToIl2Cpp();
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: false,
            extraReferences: [SharedStubRef.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppThreadScopeAnalyzer()]);

        Assert.Empty(diagnostics);
    }

    // =========================================================================
    // Wave 3 Coexistence Narrowing — SPTIL016 & SPTIL018
    // =========================================================================

    [Theory]
    [InlineData("auto", false, false)]
    [InlineData("auto", true, true)]
    [InlineData("full", true, false)]
    [InlineData("defer", false, true)]
    public async Task Sptil016_CoexistenceNarrowing_SkipsItemTemplateWhenDeferred_AndRetainsOtherSevenEftBases(
        string mode,
        bool includeUpstreamGameClassAttribute,
        bool expectDeferred)
    {
        const string eightEftBasesStubSource = """
            using System;
            using Il2CppInterop.Runtime.InteropTypes;

            namespace EFT.InventoryLogic
            {
                public class ItemTemplate : Il2CppSystem.Object
                {
                    public ItemTemplate(IntPtr ptr) : base(ptr) { }
                }

                public class WeaponTemplate : ItemTemplate
                {
                    public WeaponTemplate(IntPtr ptr) : base(ptr) { }
                }

                namespace Operations
                {
                    public class BaseInventoryCommand : Il2CppSystem.Object
                    {
                        public BaseInventoryCommand(IntPtr ptr) : base(ptr) { }
                    }

                    public class CommandWithOwner : Il2CppSystem.Object
                    {
                        public CommandWithOwner(IntPtr ptr) : base(ptr) { }
                    }
                }
            }

            namespace EFT.Quests
            {
                public class Condition : Il2CppSystem.Object
                {
                    public Condition(IntPtr ptr) : base(ptr) { }
                }
            }

            namespace EFT.Hideout
            {
                public class Requirement : Il2CppSystem.Object
                {
                    public Requirement(IntPtr ptr) : base(ptr) { }
                }
            }

            namespace EFT.Dialogs
            {
                public class DialogAction : Il2CppSystem.Object
                {
                    public DialogAction(IntPtr ptr) : base(ptr) { }
                }

                public class DialogCondition : Il2CppSystem.Object
                {
                    public DialogCondition(IntPtr ptr) : base(ptr) { }
                }

                public class BackendDialogNodeConditionData : Il2CppSystem.Object
                {
                    public BackendDialogNodeConditionData(IntPtr ptr) : base(ptr) { }
                }
            }
            """;

        var eftBasesRef = AnalyzerTestHarness.CompileInteropStubReference(
            "EightEftNativeJsonBases",
            eightEftBasesStubSource);

        const string source = """
            using System;
            using EFT.Dialogs;
            using EFT.Hideout;
            using EFT.InventoryLogic;
            using EFT.InventoryLogic.Operations;
            using EFT.Quests;

            namespace SampleMod;

            // Public ItemTemplate members skipped in deferred mode (upstream SPT0302 checks Public only);
            // non-public JSON-attributed members on ItemTemplate MUST stay active in ALL modes!
            public sealed class CustomDirectTemplate : ItemTemplate
            {
                public CustomDirectTemplate(IntPtr ptr) : base(ptr) { }
                public int DirectSlots;
                [System.Text.Json.Serialization.JsonPropertyName("secret_id")]
                private string _privateSecret = "";
            }

            public sealed class CustomWeaponTemplate : WeaponTemplate
            {
                public CustomWeaponTemplate(IntPtr ptr) : base(ptr) { }
                public float CustomErgonomics { get; set; }
                [System.Text.Json.Serialization.JsonInclude]
                internal int InternalWeight { get; set; }
            }

            // Kept in ALL modes: remaining 7 EFT native-Newtonsoft bases
            public sealed class CustomBaseCommand : BaseInventoryCommand
            {
                public CustomBaseCommand(IntPtr ptr) : base(ptr) { }
                public string BaseTag = "";
            }

            public sealed class CustomOwnerCommand : CommandWithOwner
            {
                public CustomOwnerCommand(IntPtr ptr) : base(ptr) { }
                public string OwnerTag = "";
            }

            public sealed class CustomQuestCondition : Condition
            {
                public CustomQuestCondition(IntPtr ptr) : base(ptr) { }
                public float TargetTime { get; set; }
            }

            public sealed class CustomHideoutReq : Requirement
            {
                public CustomHideoutReq(IntPtr ptr) : base(ptr) { }
                public int Level;
            }

            public sealed class CustomDialogAction : DialogAction
            {
                public CustomDialogAction(IntPtr ptr) : base(ptr) { }
                public bool Trigger;
            }

            public sealed class CustomDialogCondition : DialogCondition
            {
                public CustomDialogCondition(IntPtr ptr) : base(ptr) { }
                public int MinRep;
            }

            public sealed class CustomBackendDialogNode : BackendDialogNodeConditionData
            {
                public CustomBackendDialogNode(IntPtr ptr) : base(ptr) { }
                public string NodeKey = "";
            }
            """;

        var sources = includeUpstreamGameClassAttribute
            ? new[] { source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource }
            : new[] { source };

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            sources,
            includeBepInExIl2Cpp: true,
            extraReferences: [eftBasesRef]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new NativeJsonModelAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions(mode));

        var sptil016 = diagnostics.Where(static d => d.Id == "SPTIL016").ToArray();
        var messages = sptil016.Select(static d => d.GetMessage(CultureInfo.InvariantCulture)).ToArray();

        // All 7 non-ItemTemplate bases + 2 non-public JSON-attributed ItemTemplate members MUST fire in every mode
        string[] alwaysActiveFields =
        [
            "CustomDirectTemplate._privateSecret",
            "CustomWeaponTemplate.InternalWeight",
            "CustomBaseCommand.BaseTag",
            "CustomOwnerCommand.OwnerTag",
            "CustomQuestCondition.TargetTime",
            "CustomHideoutReq.Level",
            "CustomDialogAction.Trigger",
            "CustomDialogCondition.MinRep",
            "CustomBackendDialogNode.NodeKey",
        ];

        foreach (var field in alwaysActiveFields)
        {
            Assert.Contains(messages, m => m.Contains(field, StringComparison.Ordinal));
        }

        if (expectDeferred)
        {
            Assert.Equal(9, sptil016.Length);
            Assert.DoesNotContain(messages, static m => m.Contains("CustomDirectTemplate.DirectSlots", StringComparison.Ordinal));
            Assert.DoesNotContain(messages, static m => m.Contains("CustomWeaponTemplate.CustomErgonomics", StringComparison.Ordinal));
        }
        else
        {
            Assert.Equal(11, sptil016.Length);
            Assert.Contains(messages, static m => m.Contains("CustomDirectTemplate.DirectSlots", StringComparison.Ordinal));
            Assert.Contains(messages, static m => m.Contains("CustomWeaponTemplate.CustomErgonomics", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("auto", false, false)]
    [InlineData("auto", true, true)]
    [InlineData("full", true, false)]
    [InlineData("defer", false, true)]
    public async Task Sptil018_CoexistenceNarrowing_SkipsSystemTextJsonWhenDeferred_AndKeepsManagedNewtonsoft(
        string mode,
        bool includeUpstreamGameClassAttribute,
        bool expectDeferred)
    {
        const string source = """
            using System.Text.Json;
            using EFT;
            using Newtonsoft.Json;
            using Newtonsoft.Json.Linq;

            namespace SampleMod;

            public static class MixedManagedJsonUsage
            {
                public static void Run(Player player, RaidSettings settings, string json, JToken token)
                {
                    // System.Text.Json.JsonSerializer — skipped in deferred mode (upstream SPT0105)
                    _ = System.Text.Json.JsonSerializer.Serialize(player);
                    _ = System.Text.Json.JsonSerializer.Deserialize<Player>(json);
                    _ = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(settings);

                    // Managed Newtonsoft.Json — MUST stay active in all modes
                    _ = JsonConvert.SerializeObject(settings);
                    _ = JsonConvert.DeserializeObject<RaidSettings>(json);
                    JsonConvert.PopulateObject(json, settings);
                    _ = JObject.FromObject(settings);
                    _ = JToken.FromObject(settings);
                    _ = token.ToObject<RaidSettings>();
                }
            }
            """;

        var sources = includeUpstreamGameClassAttribute
            ? new[] { source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource }
            : new[] { source };

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            sources,
            includeBepInExIl2Cpp: true,
            extraReferences: [SharedStubRef.Value, ManagedNewtonsoftRef.Value]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ManagedJsonOnIl2CppAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions(mode));

        var sptil018 = diagnostics.Where(static d => d.Id == "SPTIL018").ToArray();
        var messages = sptil018.Select(static d => d.GetMessage(CultureInfo.InvariantCulture)).ToArray();

        Assert.Equal(6, messages.Count(static m => m.Contains("managed Newtonsoft.Json", StringComparison.Ordinal)));

        if (expectDeferred)
        {
            Assert.Equal(6, sptil018.Length);
            Assert.DoesNotContain(messages, static m => m.Contains("System.Text.Json", StringComparison.Ordinal));
        }
        else
        {
            Assert.Equal(9, sptil018.Length);
            Assert.Equal(3, messages.Count(static m => m.Contains("System.Text.Json", StringComparison.Ordinal)));
        }
    }
}
