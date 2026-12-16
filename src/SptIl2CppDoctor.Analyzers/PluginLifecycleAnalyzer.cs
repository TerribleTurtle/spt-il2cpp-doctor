using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace SptIl2CppDoctor.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class PluginLifecycleAnalyzer : DiagnosticAnalyzer
{
    private static readonly ImmutableHashSet<string> StrandedBasePluginUnityMessages =
        ImmutableHashSet.Create(
            StringComparer.Ordinal,
            "Awake",
            "Start",
            "Update",
            "FixedUpdate",
            "LateUpdate",
            "OnGUI",
            "OnDestroy",
            "OnEnable",
            "OnDisable");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(
            DiagnosticDescriptors.Sptil001BaseUnityPluginOnIl2Cpp,
            DiagnosticDescriptors.Sptil002StrandedUnityMessageOnBasePlugin);

    public override void Initialize(AnalysisContext context)
    {
        if (context is null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static compilationContext =>
        {
            if (!Il2CppSymbols.ReferencesBepInExIl2Cpp(compilationContext.Compilation))
            {
                return;
            }

            var deferOverlapping = CoexistencePolicy.ShouldDeferOverlappingRules(compilationContext);
            compilationContext.RegisterSymbolAction(
                symbolContext => AnalyzeNamedType(symbolContext, deferOverlapping),
                SymbolKind.NamedType);
        });
    }

    private static void AnalyzeNamedType(SymbolAnalysisContext context, bool deferOverlapping)
    {
        if (context.Symbol is not INamedTypeSymbol namedType || namedType.TypeKind != TypeKind.Class)
        {
            return;
        }

        // Upstream SPT0304 fires only when BaseUnityPlugin is an unresolved error symbol;
        // keep SPTIL001 active in deferred mode when Mono BaseUnityPlugin resolves cleanly (dual-ref projects).
        if (Il2CppSymbols.HasAttribute(namedType, "BepInEx", "BepInPlugin") &&
            InheritsMonoBaseUnityPlugin(namedType, out var isUnresolvedBaseUnityPlugin) &&
            (!deferOverlapping || !isUnresolvedBaseUnityPlugin))
        {
            context.ReportDiagnostic(
                Diagnostic.Create(
                    DiagnosticDescriptors.Sptil001BaseUnityPluginOnIl2Cpp,
                    Il2CppSymbols.GetPrimaryLocation(namedType),
                    namedType.Name));
        }

        if (!Il2CppSymbols.InheritsFrom(namedType, "BepInEx.Unity.IL2CPP", "BasePlugin"))
        {
            return;
        }

        foreach (var member in namedType.GetMembers())
        {
            if (member is not IMethodSymbol method ||
                method.IsImplicitlyDeclared ||
                method.MethodKind != MethodKind.Ordinary ||
                method.IsStatic ||
                method.IsGenericMethod ||
                method.Parameters.Length != 0 ||
                !StrandedBasePluginUnityMessages.Contains(method.Name))
            {
                continue;
            }

            if (!method.ReturnsVoid &&
                !(string.Equals(method.Name, "Start", StringComparison.Ordinal) &&
                  Il2CppSymbols.IsEnumeratorType(method.ReturnType)))
            {
                continue;
            }

            context.ReportDiagnostic(
                Diagnostic.Create(
                    DiagnosticDescriptors.Sptil002StrandedUnityMessageOnBasePlugin,
                    Il2CppSymbols.GetPrimaryLocation(method),
                    namedType.Name,
                    method.Name));
        }
    }

    private static bool InheritsMonoBaseUnityPlugin(INamedTypeSymbol namedType, out bool isUnresolvedErrorSymbol)
    {
        for (var current = namedType.BaseType; current is not null; current = current.BaseType)
        {
            if (Il2CppSymbols.IsExactType(current, "BepInEx", "BaseUnityPlugin") ||
                Il2CppSymbols.IsExactType(current, "BepInEx.Unity.Mono", "BaseUnityPlugin"))
            {
                isUnresolvedErrorSymbol = false;
                return true;
            }

            if (IsUnresolvedMonoBaseUnityPluginErrorSymbol(current))
            {
                isUnresolvedErrorSymbol = true;
                return true;
            }
        }

        isUnresolvedErrorSymbol = false;
        return false;
    }

    private static bool IsUnresolvedMonoBaseUnityPluginErrorSymbol(INamedTypeSymbol symbol)
    {
        if (symbol.TypeKind != TypeKind.Error ||
            symbol.ContainingType is not null ||
            !string.Equals(symbol.Name, "BaseUnityPlugin", StringComparison.Ordinal))
        {
            return false;
        }

        var ns = symbol.ContainingNamespace;
        if (ns is null || ns.IsGlobalNamespace)
        {
            return true;
        }

        var fullNs = ns.ToDisplayString();
        return string.Equals(fullNs, "BepInEx", StringComparison.Ordinal) ||
               string.Equals(fullNs, "BepInEx.Unity.Mono", StringComparison.Ordinal);
    }
}
