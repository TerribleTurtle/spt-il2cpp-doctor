using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace SptIl2CppDoctor.Analyzers;

internal static class ClassInjectionBaseConstructorAnalyzer
{
    private enum NonPointerBaseFailureKind
    {
        None = 0,
        NonIntPtrBaseConstructor = 1,
        ImplicitIntWidening = 2,
        ZeroOrDefaultIntPtr = 3,
    }

    internal static bool HasValidPublicIntPtrConstructor(
        INamedTypeSymbol namedType,
        ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> methodOperations)
    {
        foreach (var ctor in namedType.InstanceConstructors)
        {
            if (ctor.IsImplicitlyDeclared ||
                ctor.DeclaredAccessibility != Accessibility.Public ||
                !ClassInjectionConstructorHelpers.IsSingleIntPtrParameterConstructor(ctor))
            {
                continue;
            }

            var visited = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
            if (ForwardsParameterToBaseIntPtrConstructor(ctor, ctor.Parameters[0], methodOperations, visited))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool HasExplicitPublicIntPtrConstructor(INamedTypeSymbol namedType)
    {
        foreach (var ctor in namedType.InstanceConstructors)
        {
            if (!ctor.IsImplicitlyDeclared &&
                ctor.DeclaredAccessibility == Accessibility.Public &&
                ClassInjectionConstructorHelpers.IsSingleIntPtrParameterConstructor(ctor))
            {
                return true;
            }
        }

        return false;
    }

    internal static void AnalyzeImplicitConstructorObjectCreation(OperationAnalysisContext context)
    {
        if (context.Operation is not IObjectCreationOperation objCreation ||
            objCreation.Constructor is not { IsImplicitlyDeclared: true } implicitCtor ||
            objCreation.Type is not INamedTypeSymbol createdType ||
            createdType.IsAbstract ||
            createdType.IsGenericType ||
            Il2CppSymbols.HasGameClassAttribute(createdType) ||
            !Il2CppSymbols.IsManagedIl2CppSubclass(createdType, context.Compilation))
        {
            return;
        }

        var directBase = createdType.BaseType;
        if (directBase is null ||
            directBase.TypeKind == TypeKind.Error ||
            Il2CppSymbols.IsExactType(directBase, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase"))
        {
            return;
        }

        context.ReportDiagnostic(
            Diagnostic.Create(
                DiagnosticDescriptors.Sptil017NonPointerBaseConstructor,
                objCreation.Syntax.GetLocation(),
                BuildSptil017Message(
                    createdType,
                    implicitCtor,
                    baseCtorSignature: $"{directBase.Name}()",
                    baseTypeDisplay: directBase.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat))));
    }

    internal static void AnalyzeNonPointerBaseConstructors(
        Action<Diagnostic> reportDiagnostic,
        Compilation compilation,
        INamedTypeSymbol namedType,
        ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> methodOperations,
        bool deferOverlapping)
    {
        var directBase = namedType.BaseType;
        if (directBase is null || directBase.TypeKind == TypeKind.Error)
        {
            return;
        }

        // In deferred mode, skip NonIntPtrBaseConstructor ONLY on non-UnityEngine.Object subclasses (covered by upstream SPT0305),
        // keeping UnityEngine.Object : base() plus ZeroOrDefaultIntPtr and ImplicitIntWidening everywhere.
        var skipNonIntPtrBaseConstructor =
            deferOverlapping &&
            !Il2CppSymbols.InheritsFrom(namedType, "UnityEngine", "Object");

        foreach (var ctor in namedType.InstanceConstructors)
        {
            if (ctor.IsImplicitlyDeclared || ClassInjectionConstructorHelpers.IsSingleIntPtrParameterConstructor(ctor))
            {
                continue;
            }

            var canonicalCtor = ClassInjectionConstructorHelpers.NormalizeMethodSymbol(ctor);
            var initializer = ClassInjectionConstructorHelpers.FindConstructorInitializerInvocation(canonicalCtor, methodOperations);
            if (initializer is null)
            {
                if (skipNonIntPtrBaseConstructor || !HasImplicitParameterlessBaseInitializer(canonicalCtor, namedType))
                {
                    continue;
                }

                reportDiagnostic(
                    Diagnostic.Create(
                        DiagnosticDescriptors.Sptil017NonPointerBaseConstructor,
                        ClassInjectionConstructorHelpers.GetConstructorPrimaryLocation(ctor),
                        BuildSptil017Message(
                            namedType,
                            ctor,
                            baseCtorSignature: $"{directBase.Name}()",
                            baseTypeDisplay: directBase.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat))));
                continue;
            }

            var targetCtor = ClassInjectionConstructorHelpers.NormalizeMethodSymbol(initializer.TargetMethod);
            var targetOwner = targetCtor.ContainingType;
            if (targetOwner is null || targetOwner.TypeKind == TypeKind.Error)
            {
                continue;
            }

            if (SymbolEqualityComparer.Default.Equals(targetOwner.OriginalDefinition, namedType.OriginalDefinition))
            {
                if (TryDetectInvalidThisPointerDelegation(
                        initializer,
                        targetCtor,
                        methodOperations,
                        out var thisIsIntWidening))
                {
                    reportDiagnostic(
                        Diagnostic.Create(
                            DiagnosticDescriptors.Sptil017NonPointerBaseConstructor,
                            ClassInjectionConstructorHelpers.GetConstructorPrimaryLocation(ctor),
                            BuildSptil017ZeroOrWidenedPointerMessage(
                                namedType,
                                ctor,
                                ClassInjectionConstructorHelpers.FormatConstructorSignature(namedType, targetCtor),
                                thisIsIntWidening)));
                }

                continue;
            }

            if (CallsValidIntPtrBaseConstructor(
                    initializer,
                    targetCtor,
                    targetOwner,
                    compilation,
                    out var failureKind))
            {
                continue;
            }

            if (skipNonIntPtrBaseConstructor &&
                failureKind == NonPointerBaseFailureKind.NonIntPtrBaseConstructor)
            {
                continue;
            }

            var message = failureKind == NonPointerBaseFailureKind.NonIntPtrBaseConstructor
                ? BuildSptil017Message(
                    namedType,
                    ctor,
                    ClassInjectionConstructorHelpers.FormatConstructorSignature(targetOwner, targetCtor),
                    targetOwner.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat))
                : BuildSptil017ZeroOrWidenedPointerMessage(
                    namedType,
                    ctor,
                    ClassInjectionConstructorHelpers.FormatConstructorSignature(targetOwner, targetCtor),
                    isImplicitIntToIntPtrWidening: failureKind == NonPointerBaseFailureKind.ImplicitIntWidening);

            reportDiagnostic(
                Diagnostic.Create(
                    DiagnosticDescriptors.Sptil017NonPointerBaseConstructor,
                    ClassInjectionConstructorHelpers.GetConstructorPrimaryLocation(ctor),
                    message));
        }
    }

    private static bool ForwardsParameterToBaseIntPtrConstructor(
        IMethodSymbol ctor,
        IParameterSymbol ptrParam,
        ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> methodOperations,
        HashSet<IMethodSymbol> visited)
    {
        var canonicalCtor = ClassInjectionConstructorHelpers.NormalizeMethodSymbol(ctor);
        if (!visited.Add(canonicalCtor))
        {
            return false;
        }

        var initializer = ClassInjectionConstructorHelpers.FindConstructorInitializerInvocation(canonicalCtor, methodOperations);
        if (initializer is null)
        {
            return (Il2CppSymbols.HasGameClassAttribute(ctor.ContainingType?.BaseType) ||
                    methodOperations.IsEmpty) &&
                   ForwardsParameterToGameClassBaseBySyntax(canonicalCtor, ptrParam);
        }

        if (initializer.IsImplicit)
        {
            return false;
        }

        IParameterSymbol? forwardedTargetParam = null;
        foreach (var argument in initializer.Arguments)
        {
            if (argument.Parameter is null)
            {
                continue;
            }

            var unwrapped = UnwrapIdentityOrIntPtrConversion(argument.Value);
            if (unwrapped is IParameterReferenceOperation paramRef &&
                IsSameNormalizedParameter(paramRef.Parameter, ptrParam))
            {
                forwardedTargetParam = argument.Parameter.OriginalDefinition;
                break;
            }
        }

        if (forwardedTargetParam is null)
        {
            return false;
        }

        var targetCtor = ClassInjectionConstructorHelpers.NormalizeMethodSymbol(initializer.TargetMethod);
        if (SymbolEqualityComparer.Default.Equals(targetCtor.ContainingType.OriginalDefinition, ctor.ContainingType.OriginalDefinition))
        {
            return ForwardsParameterToBaseIntPtrConstructor(targetCtor, forwardedTargetParam, methodOperations, visited);
        }

        return forwardedTargetParam.Type.SpecialType == SpecialType.System_IntPtr;
    }

    private static bool ForwardsParameterToGameClassBaseBySyntax(
        IMethodSymbol originalCtor,
        IParameterSymbol ptrParam)
    {
        foreach (var syntaxRef in ClassInjectionConstructorHelpers.GetConstructorSyntaxReferences(originalCtor))
        {
            var syntax = syntaxRef.GetSyntax();
            if (syntax is ConstructorDeclarationSyntax { Initializer: { } init } ctorSyntax &&
                init.IsKind(SyntaxKind.BaseConstructorInitializer) &&
                init.ArgumentList.Arguments.Count == 1)
            {
                var paramName = ptrParam.Ordinal >= 0 && ptrParam.Ordinal < ctorSyntax.ParameterList.Parameters.Count
                    ? ctorSyntax.ParameterList.Parameters[ptrParam.Ordinal].Identifier.ValueText
                    : ptrParam.Name;
                var expr = ClassInjectionConstructorHelpers.UnwrapParenthesesAndIntPtrCastSyntax(init.ArgumentList.Arguments[0].Expression);
                if (expr is IdentifierNameSyntax id &&
                    string.Equals(id.Identifier.ValueText, paramName, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            else if (syntax is ClassDeclarationSyntax { ParameterList: { } paramList, BaseList: { } baseList })
            {
                var paramName = ptrParam.Ordinal >= 0 && ptrParam.Ordinal < paramList.Parameters.Count
                    ? paramList.Parameters[ptrParam.Ordinal].Identifier.ValueText
                    : ptrParam.Name;
                foreach (var baseEntry in baseList.Types)
                {
                    if (baseEntry is PrimaryConstructorBaseTypeSyntax primaryBase &&
                        primaryBase.ArgumentList.Arguments.Count == 1)
                    {
                        var expr = ClassInjectionConstructorHelpers.UnwrapParenthesesAndIntPtrCastSyntax(primaryBase.ArgumentList.Arguments[0].Expression);
                        if (expr is IdentifierNameSyntax id &&
                            string.Equals(id.Identifier.ValueText, paramName, StringComparison.Ordinal))
                        {
                            return true;
                        }
                    }
                }
            }
        }

        return false;
    }

    private static bool IsSameNormalizedParameter(IParameterSymbol first, IParameterSymbol second)
    {
        var firstOriginal = first.OriginalDefinition;
        var secondOriginal = second.OriginalDefinition;
        if (SymbolEqualityComparer.Default.Equals(firstOriginal, secondOriginal))
        {
            return true;
        }

        if (firstOriginal.Ordinal != secondOriginal.Ordinal)
        {
            return false;
        }

        return firstOriginal.ContainingSymbol is IMethodSymbol firstMethod &&
               secondOriginal.ContainingSymbol is IMethodSymbol secondMethod &&
               SymbolEqualityComparer.Default.Equals(
                   ClassInjectionConstructorHelpers.NormalizeMethodSymbol(firstMethod),
                   ClassInjectionConstructorHelpers.NormalizeMethodSymbol(secondMethod));
    }

    private static string BuildSptil017Message(
        INamedTypeSymbol namedType,
        IMethodSymbol ctor,
        string baseCtorSignature,
        string baseTypeDisplay)
    {
        var ctorSignature = ClassInjectionConstructorHelpers.FormatConstructorSignature(namedType, ctor);
        return $"Constructor '{ctorSignature}' on managed Il2CppObjectBase subclass '{namedType.Name}' chains to non-IntPtr base constructor '{baseCtorSignature}', allocating '{baseTypeDisplay}' without InjectedClassData or subclass overrides; chain to ': base(ClassInjector.DerivedConstructorPointer<{namedType.Name}>())' and call 'ClassInjector.DerivedConstructorBody(this)' (plus 'ClassInjector.InvokeBaseConstructor(this, ...)' when needed)";
    }

    private static string BuildSptil017ZeroOrWidenedPointerMessage(
        INamedTypeSymbol namedType,
        IMethodSymbol ctor,
        string targetCtorSignature,
        bool isImplicitIntToIntPtrWidening)
    {
        var ctorSignature = ClassInjectionConstructorHelpers.FormatConstructorSignature(namedType, ctor);
        if (isImplicitIntToIntPtrWidening)
        {
            return $"Constructor '{ctorSignature}' on managed Il2CppObjectBase subclass '{namedType.Name}' passes a 32-bit integer to pointer constructor '{targetCtorSignature}' via implicit 'int' -> 'nint' conversion instead of 'ClassInjector.DerivedConstructorPointer<{namedType.Name}>()'; allocate via 'ClassInjector.DerivedConstructorPointer<{namedType.Name}>()' and pass constructor arguments via 'ClassInjector.InvokeBaseConstructor(this, ...)'";
        }

        return $"Constructor '{ctorSignature}' on managed Il2CppObjectBase subclass '{namedType.Name}' passes a zero/default IntPtr to pointer constructor '{targetCtorSignature}' instead of 'ClassInjector.DerivedConstructorPointer<{namedType.Name}>()'; allocate via 'ClassInjector.DerivedConstructorPointer<{namedType.Name}>()' and call 'ClassInjector.DerivedConstructorBody(this)'";
    }

    private static bool TryDetectInvalidThisPointerDelegation(
        IInvocationOperation initializer,
        IMethodSymbol targetCtor,
        ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> methodOperations,
        out bool isImplicitIntToIntPtrWidening)
    {
        isImplicitIntToIntPtrWidening = false;
        foreach (var argument in initializer.Arguments)
        {
            if (argument.Parameter is null)
            {
                continue;
            }

            var targetParam = argument.Parameter.OriginalDefinition;
            if (targetParam.RefKind != RefKind.None ||
                targetParam.Type.SpecialType != SpecialType.System_IntPtr)
            {
                continue;
            }

            var visited = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
            if (!ForwardsParameterToBaseIntPtrConstructor(targetCtor, targetParam, methodOperations, visited))
            {
                continue;
            }

            if (IsImplicitNonPointerIntegerToIntPtrConversion(argument.Value))
            {
                isImplicitIntToIntPtrWidening = true;
                return true;
            }

            if (IsZeroOrDefaultIntPtr(argument.Value))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasImplicitParameterlessBaseInitializer(IMethodSymbol originalCtor, INamedTypeSymbol namedType)
    {
        var isPrimaryCtor = false;
        foreach (var syntaxRef in ClassInjectionConstructorHelpers.GetConstructorSyntaxReferences(originalCtor))
        {
            var syntax = syntaxRef.GetSyntax();
            if (syntax is ConstructorDeclarationSyntax ctorSyntax)
            {
                if (ctorSyntax.Initializer is not null)
                {
                    return false;
                }

                if (ctorSyntax.Body is not null || ctorSyntax.ExpressionBody is not null)
                {
                    return true;
                }
            }
            else if (syntax is ClassDeclarationSyntax { ParameterList: not null })
            {
                isPrimaryCtor = true;
            }
        }

        if (!isPrimaryCtor)
        {
            return false;
        }

        foreach (var typeSyntaxRef in namedType.DeclaringSyntaxReferences)
        {
            if (typeSyntaxRef.GetSyntax() is ClassDeclarationSyntax { BaseList: { } baseList })
            {
                foreach (var baseEntry in baseList.Types)
                {
                    if (baseEntry is PrimaryConstructorBaseTypeSyntax)
                    {
                        return false;
                    }
                }
            }
        }

        return true;
    }

    private static bool CallsValidIntPtrBaseConstructor(
        IInvocationOperation initializer,
        IMethodSymbol targetCtor,
        INamedTypeSymbol targetOwner,
        Compilation compilation,
        out NonPointerBaseFailureKind failureKind)
    {
        failureKind = NonPointerBaseFailureKind.NonIntPtrBaseConstructor;
        if (initializer.IsImplicit)
        {
            return false;
        }

        if (!Il2CppSymbols.IsManagedIl2CppSubclass(targetOwner, compilation))
        {
            if (!ClassInjectionConstructorHelpers.IsSingleIntPtrParameterConstructor(targetCtor) || initializer.Arguments.Length != 1)
            {
                return false;
            }

            var argValue = initializer.Arguments[0].Value;
            if (IsImplicitNonPointerIntegerToIntPtrConversion(argValue))
            {
                failureKind = NonPointerBaseFailureKind.ImplicitIntWidening;
                return false;
            }

            if (IsZeroOrDefaultIntPtr(argValue))
            {
                failureKind = NonPointerBaseFailureKind.ZeroOrDefaultIntPtr;
                return false;
            }

            failureKind = NonPointerBaseFailureKind.None;
            return true;
        }

        var sawFallbackFailure = NonPointerBaseFailureKind.NonIntPtrBaseConstructor;
        foreach (var argument in initializer.Arguments)
        {
            if (argument.Parameter is null)
            {
                continue;
            }

            var targetParam = argument.Parameter.OriginalDefinition;
            if (targetParam.RefKind != RefKind.None ||
                targetParam.Type.SpecialType != SpecialType.System_IntPtr)
            {
                continue;
            }

            var visited = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
            if (!ManagedAncestorConstructorForwardsIntPtrParameter(targetCtor, targetParam, compilation, visited))
            {
                continue;
            }

            if (IsImplicitNonPointerIntegerToIntPtrConversion(argument.Value))
            {
                sawFallbackFailure = NonPointerBaseFailureKind.ImplicitIntWidening;
                continue;
            }

            if (IsZeroOrDefaultIntPtr(argument.Value))
            {
                sawFallbackFailure = NonPointerBaseFailureKind.ZeroOrDefaultIntPtr;
                continue;
            }

            failureKind = NonPointerBaseFailureKind.None;
            return true;
        }

        failureKind = sawFallbackFailure;
        return false;
    }

    private static bool IsZeroOrDefaultIntPtr(IOperation operation)
    {
        var unwrapped = UnwrapIdentityOrIntPtrConversion(operation);
        if (unwrapped is IDefaultValueOperation)
        {
            return true;
        }

        if (unwrapped is IFieldReferenceOperation fieldRef &&
            string.Equals(fieldRef.Field.Name, "Zero", StringComparison.Ordinal) &&
            fieldRef.Field.ContainingType?.SpecialType == SpecialType.System_IntPtr)
        {
            return true;
        }

        if (unwrapped is IObjectCreationOperation { Type.SpecialType: SpecialType.System_IntPtr } creation)
        {
            return creation.Arguments.Length == 0 ||
                   (creation.Arguments.Length == 1 && IsZeroIntegerConstant(creation.Arguments[0].Value));
        }

        return IsZeroIntegerConstant(unwrapped);
    }

    private static bool IsZeroIntegerConstant(IOperation operation)
    {
        if (!operation.ConstantValue.HasValue)
        {
            return false;
        }

        return operation.ConstantValue.Value switch
        {
            int i => i == 0,
            long l => l == 0L,
            short s => s == 0,
            sbyte sb => sb == 0,
            byte b => b == 0,
            ushort us => us == 0,
            uint ui => ui == 0U,
            ulong ul => ul == 0UL,
            _ => false,
        };
    }

    private static bool IsImplicitNonPointerIntegerToIntPtrConversion(IOperation operation)
    {
        if (operation is IConversionOperation { IsImplicit: true } conversion &&
            conversion.Type?.SpecialType == SpecialType.System_IntPtr &&
            conversion.Operand.Type is { } operandType)
        {
            return operandType.SpecialType is
                SpecialType.System_SByte or
                SpecialType.System_Byte or
                SpecialType.System_Int16 or
                SpecialType.System_UInt16 or
                SpecialType.System_Int32;
        }

        return false;
    }

    private static bool ManagedAncestorConstructorForwardsIntPtrParameter(
        IMethodSymbol ancestorCtor,
        IParameterSymbol intPtrParam,
        Compilation compilation,
        HashSet<IMethodSymbol> visited)
    {
        var originalCtor = ClassInjectionConstructorHelpers.NormalizeMethodSymbol(ancestorCtor);
        if (!visited.Add(originalCtor))
        {
            return false;
        }

        if (originalCtor.DeclaringSyntaxReferences.IsEmpty && originalCtor.PartialImplementationPart is null)
        {
            return true;
        }

        if (Il2CppSymbols.HasGameClassAttribute(originalCtor.ContainingType) &&
            ClassInjectionConstructorHelpers.IsSingleIntPtrParameterConstructor(originalCtor))
        {
            return true;
        }

        foreach (var syntaxRef in ClassInjectionConstructorHelpers.GetConstructorSyntaxReferences(originalCtor))
        {
            var syntax = syntaxRef.GetSyntax();
            if (syntax is ConstructorDeclarationSyntax ctorSyntax)
            {
                if (ctorSyntax.Initializer is { } initializer)
                {
                    var paramName = intPtrParam.Ordinal >= 0 && intPtrParam.Ordinal < ctorSyntax.ParameterList.Parameters.Count
                        ? ctorSyntax.ParameterList.Parameters[intPtrParam.Ordinal].Identifier.ValueText
                        : intPtrParam.Name;
                    if (InitializerSyntaxForwardsIntPtrParameter(
                            originalCtor,
                            paramName,
                            initializer.ArgumentList,
                            isThisInitializer: string.Equals(initializer.ThisOrBaseKeyword.ValueText, "this", StringComparison.Ordinal),
                            compilation,
                            visited))
                    {
                        return true;
                    }
                }
            }
            else if (syntax is ClassDeclarationSyntax { ParameterList: not null, BaseList: { } baseList })
            {
                foreach (var baseEntry in baseList.Types)
                {
                    if (baseEntry is PrimaryConstructorBaseTypeSyntax primaryBase &&
                        InitializerSyntaxForwardsIntPtrParameter(
                            originalCtor,
                            intPtrParam.Name,
                            primaryBase.ArgumentList,
                            isThisInitializer: false,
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

    private static bool InitializerSyntaxForwardsIntPtrParameter(
        IMethodSymbol sourceCtor,
        string intPtrParamName,
        ArgumentListSyntax argumentList,
        bool isThisInitializer,
        Compilation compilation,
        HashSet<IMethodSymbol> visited)
    {
        var arguments = argumentList.Arguments;
        var forwardedArgIndex = -1;
        string? forwardedNamedParam = null;

        for (var i = 0; i < arguments.Count; i++)
        {
            var expr = ClassInjectionConstructorHelpers.UnwrapParenthesesAndIntPtrCastSyntax(arguments[i].Expression);
            if (expr is IdentifierNameSyntax id &&
                string.Equals(id.Identifier.ValueText, intPtrParamName, StringComparison.Ordinal))
            {
                forwardedArgIndex = i;
                forwardedNamedParam = arguments[i].NameColon?.Name.Identifier.ValueText;
                break;
            }
        }

        if (forwardedArgIndex < 0)
        {
            return false;
        }

        var targetType = isThisInitializer
            ? sourceCtor.ContainingType
            : sourceCtor.ContainingType.BaseType;
        if (targetType is null || targetType.TypeKind == TypeKind.Error)
        {
            return true;
        }

        if (!Il2CppSymbols.IsManagedIl2CppSubclass(targetType, compilation))
        {
            return arguments.Count == 1 && HasAccessibleSingleIntPtrConstructor(targetType);
        }

        if (!isThisInitializer && Il2CppSymbols.HasGameClassAttribute(targetType))
        {
            return arguments.Count == 1;
        }

        foreach (var candidate in targetType.InstanceConstructors)
        {
            if (candidate.IsImplicitlyDeclared || !ClassInjectionConstructorHelpers.AcceptsArgumentCount(candidate, arguments.Count))
            {
                continue;
            }

            var candidateParam = ResolveCandidateParameter(candidate.OriginalDefinition, forwardedArgIndex, forwardedNamedParam);
            if (candidateParam is null ||
                candidateParam.RefKind != RefKind.None ||
                candidateParam.Type.SpecialType != SpecialType.System_IntPtr)
            {
                continue;
            }

            var branchVisited = new HashSet<IMethodSymbol>(visited, SymbolEqualityComparer.Default);
            if (ManagedAncestorConstructorForwardsIntPtrParameter(candidate.OriginalDefinition, candidateParam, compilation, branchVisited))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasAccessibleSingleIntPtrConstructor(INamedTypeSymbol targetType)
    {
        foreach (var ctor in targetType.InstanceConstructors)
        {
            if (ctor.DeclaredAccessibility != Accessibility.Private &&
                ClassInjectionConstructorHelpers.IsSingleIntPtrParameterConstructor(ctor))
            {
                return true;
            }
        }

        return false;
    }

    private static IParameterSymbol? ResolveCandidateParameter(
        IMethodSymbol candidate,
        int argIndex,
        string? namedParam)
    {
        if (!string.IsNullOrEmpty(namedParam))
        {
            foreach (var param in candidate.Parameters)
            {
                if (string.Equals(param.Name, namedParam, StringComparison.Ordinal))
                {
                    return param;
                }
            }

            return null;
        }

        return argIndex < candidate.Parameters.Length ? candidate.Parameters[argIndex] : null;
    }

    private static IOperation UnwrapIdentityOrIntPtrConversion(IOperation operation)
    {
        var current = operation;
        while (current is IParenthesizedOperation or IConversionOperation)
        {
            if (current is IParenthesizedOperation paren)
            {
                current = paren.Operand;
                continue;
            }

            var conversion = (IConversionOperation)current;
            if (conversion.Conversion.IsIdentity ||
                conversion.Type?.SpecialType == SpecialType.System_IntPtr)
            {
                current = conversion.Operand;
                continue;
            }

            break;
        }

        return current;
    }
}
