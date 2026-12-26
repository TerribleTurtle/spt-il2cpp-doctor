using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace SptIl2CppDoctor.Analyzers;

internal static class InvokeBaseConstructorAnalyzer
{
    internal static void AnalyzeDerivedConstructorPointerFlows(
        Action<Diagnostic> reportDiagnostic,
        Compilation compilation,
        INamedTypeSymbol namedType,
        ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> methodOperations,
        bool deferOverlapping)
    {
        if (deferOverlapping && !ClassInjectionConstructorHelpers.HasMultipleNonIntPtrConstructors(namedType))
        {
            return;
        }

        var nativeBase = FindNearestNativeIl2CppBase(namedType, compilation);
        if (!RequiresNativeBaseConstructorInvocation(nativeBase))
        {
            return;
        }

        List<IMethodSymbol>? missingInvokeBaseCtors = null;
        var anyConstructorCallsInvokeBase = false;

        foreach (var ctor in namedType.InstanceConstructors)
        {
            if (ctor.IsImplicitlyDeclared)
            {
                continue;
            }

            var canonicalCtor = ClassInjectionConstructorHelpers.NormalizeMethodSymbol(ctor);
            var initializer = ClassInjectionConstructorHelpers.FindConstructorInitializerInvocation(canonicalCtor, methodOperations);
            IOperation? effectiveInitializer = initializer;
            if (effectiveInitializer is null && Il2CppSymbols.HasGameClassAttribute(namedType.BaseType))
            {
                effectiveInitializer = ClassInjectionConstructorHelpers.FindConstructorBodyInitializerOperation(canonicalCtor, methodOperations);
            }

            var callsInvokeBase = false;
            var checkedInvokeBase = false;
            if (deferOverlapping && !ClassInjectionConstructorHelpers.IsSingleIntPtrParameterConstructor(ctor))
            {
                var anyVisited = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
                callsInvokeBase = CallsInvokeBaseConstructorInChain(canonicalCtor, methodOperations, compilation, anyVisited);
                checkedInvokeBase = true;
                if (callsInvokeBase)
                {
                    anyConstructorCallsInvokeBase = true;
                }
            }

            if (effectiveInitializer is null ||
                effectiveInitializer.IsImplicit ||
                !ClassInjectionConstructorHelpers.ContainsDerivedConstructorPointerCall(effectiveInitializer))
            {
                continue;
            }

            if (!checkedInvokeBase)
            {
                var visited = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
                callsInvokeBase = CallsInvokeBaseConstructorInChain(canonicalCtor, methodOperations, compilation, visited);
                if (callsInvokeBase)
                {
                    anyConstructorCallsInvokeBase = true;
                }
            }

            if (!callsInvokeBase)
            {
                missingInvokeBaseCtors ??= new List<IMethodSymbol>();
                missingInvokeBaseCtors.Add(ctor);
            }
        }

        if (missingInvokeBaseCtors is null || (deferOverlapping && !anyConstructorCallsInvokeBase))
        {
            return;
        }

        foreach (var ctor in missingInvokeBaseCtors)
        {
            reportDiagnostic(
                Diagnostic.Create(
                    DiagnosticDescriptors.Sptil011MissingInvokeBaseConstructor,
                    ClassInjectionConstructorHelpers.GetConstructorPrimaryLocation(ctor),
                    ClassInjectionConstructorHelpers.FormatConstructorSignature(namedType, ctor),
                    nativeBase!.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)));
        }
    }

    private static INamedTypeSymbol? FindNearestNativeIl2CppBase(INamedTypeSymbol namedType, Compilation compilation)
    {
        var current = namedType.BaseType;
        while (current is not null && Il2CppSymbols.IsManagedIl2CppSubclass(current, compilation))
        {
            current = current.BaseType;
        }

        return current;
    }

    private static bool RequiresNativeBaseConstructorInvocation(INamedTypeSymbol? nativeBase)
    {
        if (nativeBase is null || nativeBase.TypeKind == TypeKind.Error)
        {
            return false;
        }

        var original = nativeBase.OriginalDefinition;
        if (Il2CppSymbols.IsExactType(original, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase") ||
            Il2CppSymbols.IsExactType(original, "Il2CppSystem", "Object") ||
            IsUnityEngineLifecycleObjectBase(original))
        {
            return false;
        }

        foreach (var ctor in nativeBase.InstanceConstructors)
        {
            if (ctor.DeclaredAccessibility is Accessibility.Private)
            {
                continue;
            }

            if (!ClassInjectionConstructorHelpers.IsSingleIntPtrParameterConstructor(ctor))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsUnityEngineLifecycleObjectBase(INamedTypeSymbol original)
    {
        return Il2CppSymbols.IsExactType(original, "UnityEngine", "Object") ||
               Il2CppSymbols.IsExactType(original, "UnityEngine", "Component") ||
               Il2CppSymbols.IsExactType(original, "UnityEngine", "Behaviour") ||
               Il2CppSymbols.IsExactType(original, "UnityEngine", "MonoBehaviour") ||
               Il2CppSymbols.IsExactType(original, "UnityEngine", "ScriptableObject");
    }

    private static bool CallsInvokeBaseConstructorInChain(
        IMethodSymbol currentMethod,
        ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> methodOperations,
        Compilation compilation,
        HashSet<IMethodSymbol> visited)
    {
        var original = ClassInjectionConstructorHelpers.NormalizeMethodSymbol(currentMethod);
        if (!visited.Add(original))
        {
            return false;
        }

        if (methodOperations.TryGetValue(original, out var blocks))
        {
            foreach (var block in blocks)
            {
                if (ScanOperationForInvokeBaseConstructor(block, methodOperations, compilation, visited))
                {
                    return true;
                }
            }

            return false;
        }

        return ManagedAncestorConstructorSyntaxInvokesBase(original, compilation, visited);
    }

    private static bool ScanOperationForInvokeBaseConstructor(
        IOperation root,
        ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> methodOperations,
        Compilation compilation,
        HashSet<IMethodSymbol> visited)
    {
        if (root is IAnonymousFunctionOperation)
        {
            return false;
        }

        if (root is IInvocationOperation invocation)
        {
            var target = invocation.TargetMethod;
            if (string.Equals(target.Name, "InvokeBaseConstructor", StringComparison.Ordinal) &&
                Il2CppSymbols.IsExactType(target.ContainingType, "Il2CppInterop.Runtime.Injection", "ClassInjector"))
            {
                return true;
            }

            if (target.MethodKind == MethodKind.Constructor &&
                Il2CppSymbols.IsManagedIl2CppSubclass(target.ContainingType, compilation) &&
                CallsInvokeBaseConstructorInChain(
                    ClassInjectionConstructorHelpers.NormalizeMethodSymbol(target),
                    methodOperations,
                    compilation,
                    visited))
            {
                return true;
            }

            if (target.MethodKind == MethodKind.Ordinary &&
                !target.IsStatic &&
                Il2CppSymbols.IsManagedIl2CppSubclass(target.ContainingType, compilation) &&
                CallsInvokeBaseConstructorInChain(
                    ClassInjectionConstructorHelpers.NormalizeMethodSymbol(target),
                    methodOperations,
                    compilation,
                    visited))
            {
                return true;
            }
        }

        foreach (var child in root.ChildOperations)
        {
            if (ScanOperationForInvokeBaseConstructor(child, methodOperations, compilation, visited))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ManagedAncestorConstructorSyntaxInvokesBase(
        IMethodSymbol ancestorCtor,
        Compilation compilation,
        HashSet<IMethodSymbol> visited)
    {
        foreach (var syntaxRef in ClassInjectionConstructorHelpers.GetConstructorSyntaxReferences(ancestorCtor))
        {
            var syntax = syntaxRef.GetSyntax();
            if (syntax is ConstructorDeclarationSyntax ctorSyntax)
            {
                if (SyntaxNodeContainsInvokeBaseConstructor(ctorSyntax.Body) ||
                    SyntaxNodeContainsInvokeBaseConstructor(ctorSyntax.ExpressionBody))
                {
                    return true;
                }

                if (ctorSyntax.Initializer is { } initializer)
                {
                    var argCount = initializer.ArgumentList.Arguments.Count;
                    var targetType = initializer.ThisOrBaseKeyword.ValueText == "this"
                        ? ancestorCtor.ContainingType
                        : ancestorCtor.ContainingType.BaseType;

                    if (TryRecurseManagedConstructorTargets(targetType, argCount, compilation, visited))
                    {
                        return true;
                    }
                }
            }
            else if (syntax is MethodDeclarationSyntax methodSyntax)
            {
                if (SyntaxNodeContainsInvokeBaseConstructor(methodSyntax.Body) ||
                    SyntaxNodeContainsInvokeBaseConstructor(methodSyntax.ExpressionBody))
                {
                    return true;
                }
            }
            else if (syntax is ClassDeclarationSyntax { BaseList: { } baseList })
            {
                foreach (var baseEntry in baseList.Types)
                {
                    if (baseEntry is PrimaryConstructorBaseTypeSyntax primaryBase &&
                        TryRecurseManagedConstructorTargets(
                            ancestorCtor.ContainingType.BaseType,
                            primaryBase.ArgumentList.Arguments.Count,
                            compilation,
                            visited))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool SyntaxNodeContainsInvokeBaseConstructor(SyntaxNode? node)
    {
        if (node is null)
        {
            return false;
        }

        foreach (var invocation in node.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
        {
            if (IsInvokeBaseConstructorSyntax(invocation))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryRecurseManagedConstructorTargets(
        INamedTypeSymbol? targetType,
        int argCount,
        Compilation compilation,
        HashSet<IMethodSymbol> visited)
    {
        if (!Il2CppSymbols.IsManagedIl2CppSubclass(targetType, compilation))
        {
            return false;
        }

        foreach (var candidate in targetType!.InstanceConstructors)
        {
            if (!candidate.IsImplicitlyDeclared &&
                ClassInjectionConstructorHelpers.AcceptsArgumentCount(candidate, argCount) &&
                visited.Add(candidate.OriginalDefinition) &&
                ManagedAncestorConstructorSyntaxInvokesBase(candidate.OriginalDefinition, compilation, visited))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsInvokeBaseConstructorSyntax(InvocationExpressionSyntax invocation)
    {
        var invokedName = invocation.Expression switch
        {
            MemberAccessExpressionSyntax memberAccess => memberAccess.Name.Identifier.ValueText,
            SimpleNameSyntax simpleName => simpleName.Identifier.ValueText,
            _ => null,
        };

        return string.Equals(invokedName, "InvokeBaseConstructor", StringComparison.Ordinal);
    }
}
