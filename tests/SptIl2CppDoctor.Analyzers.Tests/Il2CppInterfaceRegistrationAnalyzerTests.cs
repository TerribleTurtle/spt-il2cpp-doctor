using System.Globalization;
using Microsoft.CodeAnalysis;
using SptIl2CppDoctor.Analyzers.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Analyzers.Tests;

public sealed class Il2CppInterfaceRegistrationAnalyzerTests
{
    internal const string Il2CppInterfaceStubSource = """
        using System;
        using System.Collections.Generic;
        using Il2CppInterop.Runtime.InteropTypes;

        namespace Il2CppInterop.Runtime.Attributes
        {
            [AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
            public sealed class Il2CppImplementsAttribute : Attribute
            {
                public Il2CppImplementsAttribute(params Type[] interfaces) => Interfaces = interfaces;
                public Type[] Interfaces { get; }
            }
        }

        namespace UnityEngine.EventSystems
        {
            public interface IEventSystemHandler : IIl2CppObjectBase { }
            public interface IPointerClickHandler : IEventSystemHandler { }
            public interface IPointerEnterHandler : IEventSystemHandler { }
            public interface IPointerExitHandler : IEventSystemHandler { }
            public interface IBeginDragHandler : IEventSystemHandler { }
        }

        namespace EFT.UI
        {
            public class BaseEventBehaviour : UnityEngine.MonoBehaviour, UnityEngine.EventSystems.IEventSystemHandler
            {
                public BaseEventBehaviour(IntPtr ptr) : base(ptr) { }
            }
        }
        """;

    internal static readonly Lazy<PortableExecutableReference> Il2CppInterfaceStubRef = new(() =>
        AnalyzerTestHarness.CompileInteropStubReference("Il2CppInterfaceStubs", Il2CppInterfaceStubSource));

    [Fact]
    public async Task Flags_MissingTransitiveBaseInterface_InRegisterTypeOptions_Collection_AndIl2CppImplements()
    {
        const string source = """
            using System;
            using Il2CppInterop.Runtime.Attributes;
            using Il2CppInterop.Runtime.Injection;
            using UnityEngine;
            using UnityEngine.EventSystems;

            namespace SampleMod;

            [Il2CppImplements(typeof(IPointerClickHandler))]
            public sealed class AttrTrigger : MonoBehaviour, IPointerClickHandler
            {
                public AttrTrigger(IntPtr p) : base(p) { }
            }

            public sealed class ExplicitCollectionTrigger : MonoBehaviour, IPointerClickHandler, IPointerEnterHandler
            {
                public ExplicitCollectionTrigger(IntPtr p) : base(p) { }

                public static void Register()
                {
                    ClassInjector.RegisterTypeInIl2Cpp<ExplicitCollectionTrigger>(new RegisterTypeOptions
                    {
                        Interfaces = new Il2CppInterfaceCollection(new[] { typeof(IPointerClickHandler), typeof(IPointerEnterHandler) })
                    });

                    ClassInjector.RegisterTypeInIl2Cpp<ExplicitCollectionTrigger>(new RegisterTypeOptions
                    {
                        Interfaces = new[] { typeof(IBeginDragHandler) }
                    });

                    ClassInjector.RegisterTypeInIl2Cpp<ExplicitCollectionTrigger>(new RegisterTypeOptions
                    {
                        Interfaces = new Il2CppInterfaceCollection([typeof(IPointerExitHandler)])
                    });
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [Il2CppInterfaceStubRef.Value]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppInterfaceRegistrationAnalyzer()]);

        var sptil024 = diagnostics.Where(static d => d.Id == "SPTIL024").ToArray();
        Assert.Equal(4, sptil024.Length);
        Assert.All(sptil024, static d =>
        {
            Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
            Assert.Contains("IEventSystemHandler", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task Ignores_CompleteLists_AutoDiscovery_BaseInheritedInterfaces_DynamicArrays_AndNonIl2Cpp()
    {
        const string source = """
            using System;
            using EFT.UI;
            using Il2CppInterop.Runtime.Attributes;
            using Il2CppInterop.Runtime.Injection;
            using UnityEngine;
            using UnityEngine.EventSystems;

            namespace SampleMod;

            [Il2CppImplements(typeof(IPointerClickHandler), typeof(IEventSystemHandler))]
            public sealed class CompleteAttrTrigger : MonoBehaviour, IPointerClickHandler
            {
                public CompleteAttrTrigger(IntPtr p) : base(p) { }
            }

            [Il2CppImplements(typeof(IPointerClickHandler))]
            public sealed class InheritedBaseTrigger : BaseEventBehaviour, IPointerClickHandler
            {
                public InheritedBaseTrigger(IntPtr p) : base(p) { }
            }

            public sealed class CleanRegistrations : MonoBehaviour, IPointerClickHandler
            {
                public CleanRegistrations(IntPtr p) : base(p) { }

                public static void Register(params Type[] dynamicInterfaces)
                {
                    ClassInjector.RegisterTypeInIl2Cpp<CleanRegistrations>();
                    ClassInjector.RegisterTypeInIl2Cpp<CleanRegistrations>(new RegisterTypeOptions
                    {
                        Interfaces = new Il2CppInterfaceCollection(new[] { typeof(IPointerClickHandler), typeof(IEventSystemHandler) })
                    });
                    ClassInjector.RegisterTypeInIl2Cpp<CleanRegistrations>(new RegisterTypeOptions
                    {
                        Interfaces = dynamicInterfaces
                    });
                    ClassInjector.RegisterTypeInIl2Cpp<InheritedBaseTrigger>(new RegisterTypeOptions
                    {
                        Interfaces = new[] { typeof(IPointerClickHandler) }
                    });
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [Il2CppInterfaceStubRef.Value]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppInterfaceRegistrationAnalyzer()]);

        Assert.DoesNotContain(diagnostics, static d => d.Id == "SPTIL024");

        // Self-gating on non-IL2CPP projects
        const string nonIl2CppSource = """
            using System;
            using Il2CppInterop.Runtime.Attributes;
            using UnityEngine;
            using UnityEngine.EventSystems;

            namespace NonIl2CppMod;

            [Il2CppImplements(typeof(IPointerClickHandler))]
            public sealed class DormantTrigger : MonoBehaviour
            {
                public DormantTrigger(IntPtr p) : base(p) { }
            }
            """;

        var nonIl2CppComp = AnalyzerTestHarness.CreateModCompilation(
            nonIl2CppSource,
            includeBepInExIl2Cpp: false,
            extraReferences: [Il2CppInterfaceStubRef.Value]);

        var nonIl2CppDiags = await AnalyzerTestHarness.RunAnalyzersAsync(
            nonIl2CppComp,
            [new Il2CppInterfaceRegistrationAnalyzer()]);
        Assert.DoesNotContain(nonIl2CppDiags, static d => d.Id == "SPTIL024");
    }

    [Theory]
    [InlineData("auto", false)]
    [InlineData("auto", true)]
    [InlineData("full", true)]
    [InlineData("defer", true)]
    public async Task StaysActive_AcrossAllCoexistenceModes(string mode, bool includeUpstreamGameClass)
    {
        const string source = """
            using System;
            using Il2CppInterop.Runtime.Attributes;
            using UnityEngine;
            using UnityEngine.EventSystems;

            namespace SampleMod;

            [Il2CppImplements(typeof(IPointerClickHandler))]
            public sealed class Trigger : MonoBehaviour, IPointerClickHandler
            {
                public Trigger(IntPtr p) : base(p) { }
            }
            """;

        var sources = includeUpstreamGameClass
            ? new[] { source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource }
            : new[] { source };

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            sources,
            includeBepInExIl2Cpp: true,
            extraReferences: [Il2CppInterfaceStubRef.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppInterfaceRegistrationAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions(mode));

        Assert.Single(diagnostics, static d => d.Id == "SPTIL024");
    }
}
