using System.Globalization;
using Microsoft.CodeAnalysis;
using SptIl2CppDoctor.Analyzers.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Analyzers.Tests;

public sealed class Il2CppInterfaceEqualityAnalyzerTests
{
    private const string InterfaceEqStubSource = """
        using System;
        using Il2CppInterop.Runtime.InteropTypes;

        namespace EFT
        {
            public interface IItemOwner : IIl2CppObjectBase
            {
                IntPtr Pointer { get; }
            }

            public interface ISession : IIl2CppObjectBase
            {
                IntPtr Pointer { get; }
            }

            public class ConcreteOwner : Il2CppSystem.Object, IItemOwner
            {
                public ConcreteOwner(IntPtr ptr) : base(ptr) { }
                public IntPtr Pointer => IntPtr.Zero;
                public static bool operator ==(ConcreteOwner? a, ConcreteOwner? b) => a?.Pointer == b?.Pointer;
                public static bool operator !=(ConcreteOwner? a, ConcreteOwner? b) => !(a == b);
                public override bool Equals(object? obj) => base.Equals(obj);
                public override int GetHashCode() => 0;
            }

            public class Sprite : UnityEngine.Object
            {
                public Sprite(IntPtr ptr) : base(ptr) { }
            }
        }
        """;

    private static readonly Lazy<PortableExecutableReference> InterfaceEqStubRef = new(() =>
        AnalyzerTestHarness.CompileInteropStubReference("InterfaceEqStubs", InterfaceEqStubSource));

    [Fact]
    public async Task Flags_InterfaceReferenceEquality_AndNonNullReferenceEquals()
    {
        const string source = """
            using EFT;
            using Il2CppInterop.Runtime.InteropTypes;

            namespace SampleMod;

            public static class EqualityTraps
            {
                public static bool CompareInterfaces(IItemOwner a, IItemOwner b, ConcreteOwner concrete, object obj, ISession s1, ISession s2)
                {
                    // 1. interface == interface (OperatorMethod == null)
                    var eq1 = a == b;

                    // 2. interface != interface (OperatorMethod == null)
                    var eq2 = a != b;

                    // 3. interface == concrete Il2CppObjectBase (still OperatorMethod == null because interface cannot convert to ConcreteOwner)
                    var eq3 = a == concrete;

                    // 4. interface == object
                    var eq4 = a == obj;

                    // 5. object.ReferenceEquals on two non-null IIl2CppObjectBase interfaces
                    var eq5 = object.ReferenceEquals(s1, s2);

                    // 6. object.ReferenceEquals with one IIl2CppObjectBase interface and one concrete Il2CppObjectBase
                    var eq6 = ReferenceEquals(a, concrete);

                    return eq1 || eq2 || eq3 || eq4 || eq5 || eq6;
                }

                // 7. Generic method constrained only to IIl2CppObjectBase interface
                public static bool CompareGeneric<T>(T left, T right) where T : class, IItemOwner =>
                    left == right;
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [InterfaceEqStubRef.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppInterfaceEqualityAnalyzer()]);

        var hits = diags.Where(static d => d.Id == "SPTIL029").ToArray();
        Assert.Equal(7, hits.Length);
        Assert.All(hits, static d =>
        {
            Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
            Assert.Contains("Pointer", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task DoesNotFlag_NullChecks_PointerComparisons_ConcreteOperators_ConcreteReferenceEquals_OrManagedInterfaces()
    {
        const string source = """
            using System;
            using EFT;
            using Il2CppInterop.Runtime.InteropTypes;

            namespace SampleMod;

            public interface IPlainManagedInterface { }

            public sealed class CustomEquatable : Il2CppSystem.Object, IEquatable<IItemOwner>
            {
                public CustomEquatable(IntPtr ptr) : base(ptr) { }

                public bool Equals(IItemOwner? other)
                {
                    if (ReferenceEquals(this, other))
                    {
                        return true;
                    }

                    return other is not null;
                }
            }

            public static class SafeComparisons
            {
                public static bool AllSafe(
                    IItemOwner? a,
                    IItemOwner? b,
                    ConcreteOwner c1,
                    ConcreteOwner c2,
                    Sprite s1,
                    Sprite s2,
                    IPlainManagedInterface m1,
                    IPlainManagedInterface m2)
                {
                    // 1. Null and default checks on interfaces
                    var n1 = a == null;
                    var n2 = a != null;
                    var n3 = a == default;
                    var n4 = a is null;
                    var n5 = a is not null;
                    var n6 = object.ReferenceEquals(a, null);
                    var n7 = object.ReferenceEquals(null, b);

                    // 2. Native pointer comparison on IIl2CppObjectBase
                    var p1 = a?.Pointer == b?.Pointer;
                    var p2 = a?.Pointer != b?.Pointer;

                    // 3. Concrete Il2CppObjectBase operator == / != (OperatorMethod != null)
                    var cEq = c1 == c2 || c1 != c2;

                    // 4. Concrete UnityEngine.Object ReferenceEquals (explicitly allowed per BL-44)
                    var sEq = object.ReferenceEquals(s1, s2);

                    // 5. Managed interface equality
                    var mEq = m1 == m2 || object.ReferenceEquals(m1, m2);

                    return n1 || n2 || n3 || n4 || n5 || n6 || n7 || p1 || p2 || cEq || sEq || mEq;
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [InterfaceEqStubRef.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppInterfaceEqualityAnalyzer()]);

        Assert.DoesNotContain(diags, static d => d.Id == "SPTIL029");
    }

    [Fact]
    public async Task SelfGates_OnNonIl2CppCompilation()
    {
        const string source = """
            using EFT;

            namespace SampleMod;

            public static class Probe
            {
                public static bool Check(IItemOwner a, IItemOwner b) => a == b;
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: false,
            extraReferences: [InterfaceEqStubRef.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppInterfaceEqualityAnalyzer()]);

        Assert.DoesNotContain(diags, static d => d.Id == "SPTIL029");
    }

    [Theory]
    [InlineData("auto", false)]
    [InlineData("auto", true)]
    [InlineData("full", true)]
    [InlineData("defer", true)]
    public async Task StaysActive_AcrossAllCoexistenceModes(string mode, bool includeUpstreamGameClass)
    {
        const string source = """
            using EFT;

            namespace SampleMod;

            public static class Probe
            {
                public static bool Check(IItemOwner a, IItemOwner b) => a == b;
            }
            """;

        var sources = includeUpstreamGameClass
            ? new[] { source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource }
            : new[] { source };

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            sources,
            includeBepInExIl2Cpp: true,
            extraReferences: [InterfaceEqStubRef.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppInterfaceEqualityAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions(mode));

        Assert.Single(diags, static d => d.Id == "SPTIL029");
    }
}
