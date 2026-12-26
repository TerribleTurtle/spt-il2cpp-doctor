using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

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

    private static readonly ImmutableHashSet<string> DistinctiveLegacyChainloaderMembers =
        ImmutableHashSet.Create(
            StringComparer.Ordinal,
            "PluginInfos",
            "DependencyErrors");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(
            DiagnosticDescriptors.Sptil001BaseUnityPluginOnIl2Cpp,
            DiagnosticDescriptors.Sptil002StrandedUnityMessageOnBasePlugin,
            DiagnosticDescriptors.Sptil022LegacyChainloaderApi);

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
            CollectGlobalLegacyChainloaderUsings(
                compilationContext.Compilation,
                out var hasGlobalBootstrapUsing,
                out var globalLegacyAliases);

            var candidateStrandedMethods = new ConcurrentBag<(INamedTypeSymbol PluginType, IMethodSymbol Method)>();
            var registeredMonoBehaviours = new ConcurrentDictionary<INamedTypeSymbol, byte>(SymbolEqualityComparer.Default);
            var invokedFromLoad = new ConcurrentDictionary<IMethodSymbol, byte>(SymbolEqualityComparer.Default);
            var invokedFromMonoBehaviour = new ConcurrentBag<(INamedTypeSymbol CallerMonoBehaviour, IMethodSymbol TargetMethod)>();

            compilationContext.RegisterSymbolAction(
                symbolContext => AnalyzeNamedType(symbolContext, deferOverlapping, candidateStrandedMethods),
                SymbolKind.NamedType);

            compilationContext.RegisterOperationAction(
                opContext => AnalyzeInvocation(
                    opContext,
                    registeredMonoBehaviours,
                    invokedFromLoad,
                    invokedFromMonoBehaviour),
                OperationKind.Invocation);

            compilationContext.RegisterCompilationEndAction(
                endContext => ReportUnforwardedStrandedMethods(
                    endContext,
                    candidateStrandedMethods,
                    registeredMonoBehaviours,
                    invokedFromLoad,
                    invokedFromMonoBehaviour));

            compilationContext.RegisterSyntaxNodeAction(
                nodeContext => AnalyzeMemberAccess(nodeContext, hasGlobalBootstrapUsing, globalLegacyAliases),
                SyntaxKind.SimpleMemberAccessExpression);
        });
    }

    private static void AnalyzeNamedType(
        SymbolAnalysisContext context,
        bool deferOverlapping,
        ConcurrentBag<(INamedTypeSymbol PluginType, IMethodSymbol Method)> candidateStrandedMethods)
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

            candidateStrandedMethods.Add((namedType, method));
        }
    }

    private static void AnalyzeInvocation(
        OperationAnalysisContext context,
        ConcurrentDictionary<INamedTypeSymbol, byte> registeredMonoBehaviours,
        ConcurrentDictionary<IMethodSymbol, byte> invokedFromLoad,
        ConcurrentBag<(INamedTypeSymbol CallerMonoBehaviour, IMethodSymbol TargetMethod)> invokedFromMonoBehaviour)
    {
        var invocation = (IInvocationOperation)context.Operation;
        var target = invocation.TargetMethod;
        var compilationAssembly = context.Compilation.Assembly;

        if (string.Equals(target.Name, "AddComponent", StringComparison.Ordinal) ||
            string.Equals(target.Name, "AddUnityComponent", StringComparison.Ordinal))
        {
            var registeredType = TryExtractRegisteredMonoBehaviourType(invocation, compilationAssembly);
            if (registeredType is not null)
            {
                registeredMonoBehaviours.TryAdd(registeredType.OriginalDefinition, 0);
            }

            return;
        }

        if (target.IsStatic ||
            target.IsGenericMethod ||
            target.Parameters.Length != 0 ||
            !StrandedBasePluginUnityMessages.Contains(target.Name) ||
            target.ContainingType is not { } targetType ||
            !SymbolEqualityComparer.Default.Equals(targetType.ContainingAssembly, compilationAssembly) ||
            !Il2CppSymbols.InheritsFrom(targetType, "BepInEx.Unity.IL2CPP", "BasePlugin"))
        {
            return;
        }

        var containingSymbol = context.ContainingSymbol;
        if (containingSymbol is IMethodSymbol callerMethod &&
            !callerMethod.IsStatic &&
            callerMethod.Parameters.Length == 0 &&
            string.Equals(callerMethod.Name, "Load", StringComparison.Ordinal) &&
            callerMethod.ContainingType is { } loadOwner &&
            Il2CppSymbols.InheritsFrom(loadOwner, "BepInEx.Unity.IL2CPP", "BasePlugin"))
        {
            invokedFromLoad.TryAdd(target.OriginalDefinition, 0);
            return;
        }

        if (containingSymbol?.ContainingType is { } callerType &&
            SymbolEqualityComparer.Default.Equals(callerType.ContainingAssembly, compilationAssembly) &&
            Il2CppSymbols.InheritsFrom(callerType, "UnityEngine", "MonoBehaviour"))
        {
            invokedFromMonoBehaviour.Add((callerType.OriginalDefinition, target.OriginalDefinition));
        }
    }

    private static INamedTypeSymbol? TryExtractRegisteredMonoBehaviourType(
        IInvocationOperation invocation,
        IAssemblySymbol compilationAssembly)
    {
        var target = invocation.TargetMethod;
        if (target.TypeArguments.Length == 1 &&
            target.TypeArguments[0] is INamedTypeSymbol genericArg &&
            IsSameAssemblyMonoBehaviour(genericArg, compilationAssembly))
        {
            return genericArg;
        }

        if (invocation.Arguments.Length == 1)
        {
            var argType = TryExtractTypeOperandFromArgument(invocation.Arguments[0].Value);
            if (argType is not null && IsSameAssemblyMonoBehaviour(argType, compilationAssembly))
            {
                return argType;
            }
        }

        return null;
    }

    private static INamedTypeSymbol? TryExtractTypeOperandFromArgument(IOperation operation)
    {
        var current = operation;
        while (current is IParenthesizedOperation or IConversionOperation)
        {
            current = current is IParenthesizedOperation paren
                ? paren.Operand
                : ((IConversionOperation)current).Operand;
        }

        if (current is ITypeOfOperation typeOfOp && typeOfOp.TypeOperand is INamedTypeSymbol named)
        {
            return named;
        }

        if (current is IInvocationOperation inv &&
            Il2CppSymbols.IsExactType(inv.TargetMethod.ContainingType, "Il2CppInterop.Runtime", "Il2CppType"))
        {
            if (string.Equals(inv.TargetMethod.Name, "Of", StringComparison.Ordinal) &&
                inv.TargetMethod.TypeArguments.Length == 1 &&
                inv.TargetMethod.TypeArguments[0] is INamedTypeSymbol ofArg)
            {
                return ofArg;
            }

            if (string.Equals(inv.TargetMethod.Name, "From", StringComparison.Ordinal) &&
                inv.Arguments.Length >= 1)
            {
                return TryExtractTypeOperandFromArgument(inv.Arguments[0].Value);
            }
        }

        return null;
    }

    private static bool IsSameAssemblyMonoBehaviour(INamedTypeSymbol type, IAssemblySymbol compilationAssembly) =>
        type.TypeKind == TypeKind.Class &&
        SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilationAssembly) &&
        Il2CppSymbols.InheritsFrom(type, "UnityEngine", "MonoBehaviour");

    private static void ReportUnforwardedStrandedMethods(
        CompilationAnalysisContext context,
        ConcurrentBag<(INamedTypeSymbol PluginType, IMethodSymbol Method)> candidateStrandedMethods,
        ConcurrentDictionary<INamedTypeSymbol, byte> registeredMonoBehaviours,
        ConcurrentDictionary<IMethodSymbol, byte> invokedFromLoad,
        ConcurrentBag<(INamedTypeSymbol CallerMonoBehaviour, IMethodSymbol TargetMethod)> invokedFromMonoBehaviour)
    {
        if (candidateStrandedMethods.IsEmpty)
        {
            return;
        }

        HashSet<IMethodSymbol>? forwardedByRegisteredDriver = null;
        if (!registeredMonoBehaviours.IsEmpty && !invokedFromMonoBehaviour.IsEmpty)
        {
            foreach (var (callerMb, targetMethod) in invokedFromMonoBehaviour)
            {
                if (IsRegisteredOrBaseOfRegistered(callerMb, registeredMonoBehaviours))
                {
                    forwardedByRegisteredDriver ??= new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
                    forwardedByRegisteredDriver.Add(targetMethod);
                }
            }
        }

        foreach (var (pluginType, method) in candidateStrandedMethods)
        {
            if (IsMethodOrOverriddenForwarded(method, invokedFromLoad, forwardedByRegisteredDriver))
            {
                continue;
            }

            context.ReportDiagnostic(
                Diagnostic.Create(
                    DiagnosticDescriptors.Sptil002StrandedUnityMessageOnBasePlugin,
                    Il2CppSymbols.GetPrimaryLocation(method),
                    pluginType.Name,
                    method.Name));
        }
    }

    private static bool IsMethodOrOverriddenForwarded(
        IMethodSymbol method,
        ConcurrentDictionary<IMethodSymbol, byte> invokedFromLoad,
        HashSet<IMethodSymbol>? forwardedByRegisteredDriver)
    {
        for (var current = method; current is not null; current = current.OverriddenMethod)
        {
            var original = current.OriginalDefinition;
            if (invokedFromLoad.ContainsKey(original) ||
                (forwardedByRegisteredDriver is not null && forwardedByRegisteredDriver.Contains(original)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsRegisteredOrBaseOfRegistered(
        INamedTypeSymbol callerMb,
        ConcurrentDictionary<INamedTypeSymbol, byte> registeredMonoBehaviours)
    {
        if (registeredMonoBehaviours.ContainsKey(callerMb))
        {
            return true;
        }

        foreach (var registered in registeredMonoBehaviours.Keys)
        {
            for (var cur = registered.BaseType; cur is not null; cur = cur.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(cur.OriginalDefinition, callerMb))
                {
                    return true;
                }
            }
        }

        return false;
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

    private static void AnalyzeMemberAccess(
        SyntaxNodeAnalysisContext context,
        bool hasGlobalBootstrapUsing,
        ImmutableHashSet<string> globalLegacyAliases)
    {
        if (context.Node is not MemberAccessExpressionSyntax memberAccess ||
            memberAccess.Name is not IdentifierNameSyntax memberNameSyntax)
        {
            return;
        }

        // Ignore member accesses inside nameof(...) or non-executable namespace/using declarations.
        if (memberAccess.FirstAncestorOrSelf<UsingDirectiveSyntax>() is not null ||
            memberAccess.FirstAncestorOrSelf<BaseNamespaceDeclarationSyntax>()?.Name.Span.Contains(memberAccess.Span) == true ||
            IsInsideNameofExpression(memberAccess, context.SemanticModel, context.CancellationToken))
        {
            return;
        }

        var memberName = memberNameSyntax.Identifier.ValueText;
        if (string.IsNullOrEmpty(memberName))
        {
            return;
        }

        if (!IsLegacyChainloaderReceiver(
                memberAccess.Expression,
                memberName,
                context.SemanticModel,
                hasGlobalBootstrapUsing,
                globalLegacyAliases,
                context.CancellationToken))
        {
            return;
        }

        context.ReportDiagnostic(
            Diagnostic.Create(
                DiagnosticDescriptors.Sptil022LegacyChainloaderApi,
                memberAccess.GetLocation(),
                FormatLegacyChainloaderMessage(memberName)));
    }

    private static bool IsInsideNameofExpression(
        SyntaxNode node,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        for (var current = node.Parent; current is not null; current = current.Parent)
        {
            if (current is InvocationExpressionSyntax invocation &&
                invocation.Expression is IdentifierNameSyntax { Identifier.ValueText: "nameof" } &&
                semanticModel.GetSymbolInfo(invocation.Expression, cancellationToken).Symbol is null)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsLegacyChainloaderReceiver(
        ExpressionSyntax receiver,
        string memberName,
        SemanticModel semanticModel,
        bool hasGlobalBootstrapUsing,
        ImmutableHashSet<string> globalLegacyAliases,
        CancellationToken cancellationToken)
    {
        var symbolInfo = semanticModel.GetSymbolInfo(receiver, cancellationToken);
        if (symbolInfo.Symbol is INamedTypeSymbol namedType)
        {
            if (namedType.TypeKind != TypeKind.Error)
            {
                return IsLegacyBepInExChainloaderType(namedType);
            }

            if (IsUnresolvedLegacyChainloaderErrorSymbol(namedType))
            {
                return true;
            }
        }
        else if (symbolInfo.Symbol is not null)
        {
            return false;
        }

        if (symbolInfo.CandidateSymbols.Length > 0 &&
            symbolInfo.CandidateSymbols.Any(static c =>
                c is not IErrorTypeSymbol &&
                !(c is INamedTypeSymbol candidateType && IsLegacyBepInExChainloaderType(candidateType))))
        {
            return false;
        }

        var dottedReceiver = TryGetDottedExpressionName(receiver);
        if (dottedReceiver is null)
        {
            return false;
        }

        if (string.Equals(dottedReceiver, "BepInEx.Bootstrap.Chainloader", StringComparison.Ordinal) ||
            string.Equals(dottedReceiver, "BepInEx.Unity.Mono.Bootstrap.Chainloader", StringComparison.Ordinal))
        {
            return true;
        }

        if (receiver is IdentifierNameSyntax identifier)
        {
            var identifierText = identifier.Identifier.ValueText;
            if (string.Equals(identifierText, "Chainloader", StringComparison.Ordinal) &&
                (DistinctiveLegacyChainloaderMembers.Contains(memberName) ||
                 hasGlobalBootstrapUsing ||
                 HasBepInExBootstrapUsingInScope(receiver)))
            {
                return true;
            }

            if (globalLegacyAliases.Contains(identifierText) ||
                HasLegacyChainloaderAliasInScope(receiver, identifierText))
            {
                return true;
            }
        }

        return false;
    }

    private static void CollectGlobalLegacyChainloaderUsings(
        Compilation compilation,
        out bool hasGlobalBootstrapUsing,
        out ImmutableHashSet<string> globalLegacyAliases)
    {
        hasGlobalBootstrapUsing = false;
        ImmutableHashSet<string>.Builder? aliasBuilder = null;

        foreach (var tree in compilation.SyntaxTrees)
        {
            if (tree.GetRoot() is not CompilationUnitSyntax cu)
            {
                continue;
            }

            foreach (var u in cu.Usings)
            {
                if (!u.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword) ||
                    u.StaticKeyword.IsKind(SyntaxKind.StaticKeyword) ||
                    u.Name is null)
                {
                    continue;
                }

                if (u.Alias is null)
                {
                    var nsName = TryGetDottedName(u.Name);
                    if (string.Equals(nsName, "BepInEx.Bootstrap", StringComparison.Ordinal) ||
                        string.Equals(nsName, "BepInEx.Unity.Mono.Bootstrap", StringComparison.Ordinal))
                    {
                        hasGlobalBootstrapUsing = true;
                    }
                }
                else
                {
                    var targetName = TryGetDottedName(u.Name);
                    if (string.Equals(targetName, "BepInEx.Bootstrap.Chainloader", StringComparison.Ordinal) ||
                        string.Equals(targetName, "BepInEx.Unity.Mono.Bootstrap.Chainloader", StringComparison.Ordinal))
                    {
                        aliasBuilder ??= ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
                        aliasBuilder.Add(u.Alias.Name.Identifier.ValueText);
                    }
                }
            }
        }

        globalLegacyAliases = aliasBuilder?.ToImmutable() ?? ImmutableHashSet<string>.Empty;
    }

    private static bool IsLegacyBepInExChainloaderType(INamedTypeSymbol symbol) =>
        Il2CppSymbols.IsExactType(symbol, "BepInEx.Bootstrap", "Chainloader") ||
        Il2CppSymbols.IsExactType(symbol, "BepInEx.Unity.Mono.Bootstrap", "Chainloader");

    private static bool IsUnresolvedLegacyChainloaderErrorSymbol(INamedTypeSymbol symbol)
    {
        if (symbol.TypeKind != TypeKind.Error ||
            symbol.ContainingType is not null ||
            !string.Equals(symbol.Name, "Chainloader", StringComparison.Ordinal))
        {
            return false;
        }

        var ns = symbol.ContainingNamespace;
        if (ns is null || ns.IsGlobalNamespace)
        {
            return false;
        }

        var fullNs = ns.ToDisplayString();
        return string.Equals(fullNs, "BepInEx.Bootstrap", StringComparison.Ordinal) ||
               string.Equals(fullNs, "BepInEx.Unity.Mono.Bootstrap", StringComparison.Ordinal);
    }

    private static string? TryGetDottedExpressionName(ExpressionSyntax expression)
    {
        switch (expression)
        {
            case IdentifierNameSyntax id:
                return id.Identifier.ValueText;

            case AliasQualifiedNameSyntax aliasQualified
                when string.Equals(aliasQualified.Alias.Identifier.ValueText, "global", StringComparison.Ordinal):
                return aliasQualified.Name.Identifier.ValueText;

            case MemberAccessExpressionSyntax memberAccess
                when memberAccess.IsKind(SyntaxKind.SimpleMemberAccessExpression) &&
                     memberAccess.Name is IdentifierNameSyntax rightId:
                var left = TryGetDottedExpressionName(memberAccess.Expression);
                return left is null ? null : $"{left}.{rightId.Identifier.ValueText}";

            default:
                return null;
        }
    }

    private static bool HasBepInExBootstrapUsingInScope(SyntaxNode node)
    {
        for (var current = node; current is not null; current = current.Parent)
        {
            SyntaxList<UsingDirectiveSyntax> usings;
            if (current is BaseNamespaceDeclarationSyntax nsDecl)
            {
                usings = nsDecl.Usings;
            }
            else if (current is CompilationUnitSyntax cu)
            {
                usings = cu.Usings;
            }
            else
            {
                continue;
            }

            foreach (var u in usings)
            {
                if (u.Alias is not null || u.StaticKeyword.IsKind(SyntaxKind.StaticKeyword) || u.Name is null)
                {
                    continue;
                }

                var nsName = TryGetDottedName(u.Name);
                if (string.Equals(nsName, "BepInEx.Bootstrap", StringComparison.Ordinal) ||
                    string.Equals(nsName, "BepInEx.Unity.Mono.Bootstrap", StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool HasLegacyChainloaderAliasInScope(SyntaxNode node, string aliasName)
    {
        for (var current = node; current is not null; current = current.Parent)
        {
            SyntaxList<UsingDirectiveSyntax> usings;
            if (current is BaseNamespaceDeclarationSyntax nsDecl)
            {
                usings = nsDecl.Usings;
            }
            else if (current is CompilationUnitSyntax cu)
            {
                usings = cu.Usings;
            }
            else
            {
                continue;
            }

            foreach (var u in usings)
            {
                if (u.Alias is null ||
                    u.Name is null ||
                    !string.Equals(u.Alias.Name.Identifier.ValueText, aliasName, StringComparison.Ordinal))
                {
                    continue;
                }

                var targetName = TryGetDottedName(u.Name);
                if (string.Equals(targetName, "BepInEx.Bootstrap.Chainloader", StringComparison.Ordinal) ||
                    string.Equals(targetName, "BepInEx.Unity.Mono.Bootstrap.Chainloader", StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string? TryGetDottedName(NameSyntax name)
    {
        switch (name)
        {
            case IdentifierNameSyntax id:
                return id.Identifier.ValueText;

            case AliasQualifiedNameSyntax aliasQualified
                when string.Equals(aliasQualified.Alias.Identifier.ValueText, "global", StringComparison.Ordinal):
                return aliasQualified.Name.Identifier.ValueText;

            case QualifiedNameSyntax qualified when qualified.Right is IdentifierNameSyntax rightId:
                var left = TryGetDottedName(qualified.Left);
                return left is null ? null : $"{left}.{rightId.Identifier.ValueText}";

            default:
                return null;
        }
    }

    private static string FormatLegacyChainloaderMessage(string memberName) =>
        memberName switch
        {
            "PluginInfos" =>
                "Legacy BepInEx 5 'Chainloader.PluginInfos' does not exist under BepInEx 6 IL2CPP; use 'BepInEx.Unity.IL2CPP.IL2CPPChainloader.Instance.Plugins' (and cast 'PluginInfo.Instance' to 'BasePlugin' to access 'Config')",
            "DependencyErrors" =>
                "Legacy BepInEx 5 'Chainloader.DependencyErrors' does not exist under BepInEx 6 IL2CPP; use 'BepInEx.Unity.IL2CPP.IL2CPPChainloader.Instance.DependencyErrors'",
            "ManagerObject" =>
                "Legacy BepInEx 5 'Chainloader.ManagerObject' does not exist under BepInEx 6 IL2CPP; register components with 'AddComponent<T>()' or 'BepInEx.Unity.IL2CPP.IL2CPPChainloader.AddUnityComponent<T>()'",
            _ =>
                $"Legacy BepInEx 5 'Chainloader.{memberName}' does not exist under BepInEx 6 IL2CPP; use 'BepInEx.Unity.IL2CPP.IL2CPPChainloader.Instance'",
        };
}
