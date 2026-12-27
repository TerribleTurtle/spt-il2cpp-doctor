using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace SptIl2CppDoctor.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class PlainClassImplementsIl2CppInterfaceAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(DiagnosticDescriptors.Sptil032PlainClassImplementsIl2CppInterface);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static compilationContext =>
        {
            if (!Il2CppSymbols.ReferencesBepInExIl2Cpp(compilationContext.Compilation))
            {
                return;
            }

            compilationContext.RegisterSymbolAction(AnalyzeNamedType, SymbolKind.NamedType);
        });
    }

    private static void AnalyzeNamedType(SymbolAnalysisContext context)
    {
        if (context.Symbol is not INamedTypeSymbol { TypeKind: TypeKind.Class, IsStatic: false } type)
        {
            return;
        }

        if (!SymbolEqualityComparer.Default.Equals(type.OriginalDefinition.ContainingAssembly, context.Compilation.Assembly))
        {
            return;
        }

        for (var b = type.BaseType; b is not null; b = b.BaseType)
        {
            if (b.TypeKind == TypeKind.Error)
            {
                return;
            }
        }

        if (Il2CppSymbols.IsExactType(type, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase") ||
            Il2CppSymbols.InheritsFrom(type, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase") ||
            Il2CppSymbols.IsIl2CppGeneratedWrapper(type, context.Compilation))
        {
            return;
        }

        if (!Il2CppSymbols.ImplementsInterface(type, "Il2CppInterop.Runtime.InteropTypes", "IIl2CppObjectBase"))
        {
            return;
        }

        var matchedInterface = FindFirstIl2CppInterfaceName(type) ?? "IIl2CppObjectBase";
        var message =
            $"Plain managed class '{type.Name}' implements IL2CPP interface '{matchedInterface}' without inheriting 'Il2CppObjectBase' (or 'Il2CppSystem.Object'); passing it to IL2CPP throws InvalidCastException in IL2CPP.InterfaceToObjectBase — inherit 'Il2CppSystem.Object' (or use [GameClass]) and register the interface with ClassInjector";

        context.ReportDiagnostic(
            Diagnostic.Create(
                DiagnosticDescriptors.Sptil032PlainClassImplementsIl2CppInterface,
                Il2CppSymbols.GetPrimaryLocation(type),
                message));
    }

    private static string? FindFirstIl2CppInterfaceName(INamedTypeSymbol type)
    {
        foreach (var iface in type.Interfaces)
        {
            if (Il2CppSymbols.ImplementsInterface(iface, "Il2CppInterop.Runtime.InteropTypes", "IIl2CppObjectBase"))
            {
                return iface.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            }
        }

        foreach (var iface in type.AllInterfaces)
        {
            if (!Il2CppSymbols.IsExactType(iface, "Il2CppInterop.Runtime.InteropTypes", "IIl2CppObjectBase") &&
                Il2CppSymbols.ImplementsInterface(iface, "Il2CppInterop.Runtime.InteropTypes", "IIl2CppObjectBase"))
            {
                return iface.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            }
        }

        return null;
    }
}
