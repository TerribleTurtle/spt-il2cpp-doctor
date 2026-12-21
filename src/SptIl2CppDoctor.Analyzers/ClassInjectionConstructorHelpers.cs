using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace SptIl2CppDoctor.Analyzers;

internal static class ClassInjectionConstructorHelpers
{
    internal static bool HasPartialConstructor(INamedTypeSymbol namedType)
    {
        foreach (var ctor in namedType.InstanceConstructors)
        {
            if (ctor.IsImplicitlyDeclared)
            {
                continue;
            }

            if (ctor.IsPartialDefinition ||
                ctor.PartialDefinitionPart is not null ||
                ctor.PartialImplementationPart is not null)
            {
                return true;
            }

            foreach (var syntaxRef in ctor.DeclaringSyntaxReferences)
            {
                if (syntaxRef.GetSyntax() is ConstructorDeclarationSyntax ctorSyntax &&
                    ctorSyntax.Modifiers.Any(SyntaxKind.PartialKeyword))
                {
                    return true;
                }
            }
        }

        return false;
    }

    internal static bool HasMultipleNonIntPtrConstructors(INamedTypeSymbol namedType)
    {
        var count = 0;
        foreach (var ctor in namedType.InstanceConstructors)
        {
            if (ctor.IsImplicitlyDeclared || IsSingleIntPtrParameterConstructor(ctor))
            {
                continue;
            }

            count++;
            if (count >= 2)
            {
                return true;
            }
        }

        return false;
    }

    internal static IMethodSymbol NormalizeMethodSymbol(IMethodSymbol method) =>
        (method.PartialDefinitionPart ?? method).OriginalDefinition;

    internal static bool IsSingleIntPtrParameterConstructor(IMethodSymbol method)
    {
        return method.Parameters.Length == 1 &&
               method.Parameters[0].RefKind == RefKind.None &&
               method.Parameters[0].Type.SpecialType == SpecialType.System_IntPtr;
    }

    internal static Location GetConstructorPrimaryLocation(IMethodSymbol ctor)
    {
        var canonical = NormalizeMethodSymbol(ctor);
        return Il2CppSymbols.GetPrimaryLocation(canonical.PartialImplementationPart ?? canonical);
    }

    internal static IEnumerable<SyntaxReference> GetConstructorSyntaxReferences(IMethodSymbol ctor)
    {
        var canonical = NormalizeMethodSymbol(ctor);
        foreach (var syntaxRef in canonical.DeclaringSyntaxReferences)
        {
            yield return syntaxRef;
        }

        if (canonical.PartialImplementationPart is { } impl)
        {
            foreach (var syntaxRef in impl.DeclaringSyntaxReferences)
            {
                yield return syntaxRef;
            }
        }
    }

    internal static IInvocationOperation? FindConstructorInitializerInvocation(
        IMethodSymbol originalCtor,
        ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> methodOperations)
    {
        if (!methodOperations.TryGetValue(originalCtor, out var blocks))
        {
            return null;
        }

        return FindConstructorInitializerInvocation(blocks);
    }

    internal static IInvocationOperation? FindConstructorInitializerInvocation(ImmutableArray<IOperation> blocks)
    {
        foreach (var block in blocks)
        {
            foreach (var op in block.DescendantsAndSelf())
            {
                if (op is IInvocationOperation { TargetMethod.MethodKind: MethodKind.Constructor } ctorInvocation)
                {
                    return ctorInvocation;
                }
            }
        }

        return null;
    }

    internal static IOperation? FindConstructorBodyInitializerOperation(
        IMethodSymbol originalCtor,
        ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> methodOperations)
    {
        if (!methodOperations.TryGetValue(originalCtor, out var blocks))
        {
            return null;
        }

        return FindConstructorBodyInitializerOperation(blocks);
    }

    internal static IOperation? FindConstructorBodyInitializerOperation(ImmutableArray<IOperation> blocks)
    {
        foreach (var block in blocks)
        {
            if (block is IConstructorBodyOperation { Initializer: { } initializer })
            {
                return initializer;
            }

            if (block.Syntax is ConstructorInitializerSyntax or PrimaryConstructorBaseTypeSyntax)
            {
                return block;
            }
        }

        return null;
    }

    internal static ExpressionSyntax UnwrapParenthesesAndIntPtrCastSyntax(ExpressionSyntax expression)
    {
        var current = expression;
        while (true)
        {
            if (current is ParenthesizedExpressionSyntax parenthesized)
            {
                current = parenthesized.Expression;
                continue;
            }

            if (current is CastExpressionSyntax cast && IsIntPtrTypeSyntax(cast.Type))
            {
                current = cast.Expression;
                continue;
            }

            return current;
        }
    }

    internal static bool ContainsDerivedConstructorPointerCall(IOperation operation)
    {
        foreach (var child in operation.DescendantsAndSelf())
        {
            if (child is IInvocationOperation invocation &&
                string.Equals(invocation.TargetMethod.Name, "DerivedConstructorPointer", StringComparison.Ordinal) &&
                Il2CppSymbols.IsExactType(invocation.TargetMethod.ContainingType, "Il2CppInterop.Runtime.Injection", "ClassInjector"))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool AcceptsArgumentCount(IMethodSymbol method, int argCount)
    {
        var required = 0;
        var hasParams = false;
        foreach (var param in method.Parameters)
        {
            if (param.IsParams)
            {
                hasParams = true;
            }
            else if (!param.IsOptional)
            {
                required++;
            }
        }

        return argCount >= required && (hasParams || argCount <= method.Parameters.Length);
    }

    internal static string FormatConstructorSignature(INamedTypeSymbol namedType, IMethodSymbol ctor)
    {
        if (ctor.Parameters.Length == 0)
        {
            return $"{namedType.Name}()";
        }

        var paramList = string.Join(
            ", ",
            ctor.Parameters.Select(static p => p.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
        return $"{namedType.Name}({paramList})";
    }

    private static bool IsIntPtrTypeSyntax(TypeSyntax typeSyntax)
    {
        return typeSyntax switch
        {
            IdentifierNameSyntax id => id.Identifier.ValueText is "IntPtr" or "nint",
            QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText is "IntPtr",
            AliasQualifiedNameSyntax aliasQualified => aliasQualified.Name.Identifier.ValueText is "IntPtr",
            _ => false,
        };
    }
}
