using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using SptIl2CppDoctor.Analyzers;
using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Models;
using DoctorSeverity = SptIl2CppDoctor.Core.Models.DiagnosticSeverity;

namespace SptIl2CppDoctor.Core.Analysis;

internal sealed class UnbuiltPatchSummaryAccumulator
{
    public int TotalPatches { get; set; }
    public int ResolvedPatches { get; set; }
    public int UnresolvedDynamicPatches { get; set; }
    public int MissingTargetPatches { get; set; }
    public int MatchedMethodAddressDbPatches { get; set; }

    public PatchResolutionSummary? MergeWith(PatchResolutionSummary? existing)
    {
        if (TotalPatches == 0)
        {
            return existing;
        }

        if (existing is null)
        {
            return new PatchResolutionSummary(
                TotalPatches,
                ResolvedPatches,
                UnresolvedDynamicPatches,
                MissingTargetPatches,
                MatchedMethodAddressDbPatches);
        }

        return new PatchResolutionSummary(
            existing.TotalPatches + TotalPatches,
            existing.ResolvedPatches + ResolvedPatches,
            existing.UnresolvedDynamicPatches + UnresolvedDynamicPatches,
            existing.MissingTargetPatches + MissingTargetPatches,
            existing.MatchedMethodAddressDbPatches + MatchedMethodAddressDbPatches);
    }
}

internal static class RoslynPatchDiscovery
{
    public static void AnalyzeUnbuiltCompilation(
        CSharpCompilation compilation,
        ProjectHealthAnalyzer.DiscoveredProject project,
        InteropUniverse universe,
        List<DoctorDiagnostic> results,
        UnbuiltPatchSummaryAccumulator accumulator)
    {
        var lazyPrivateProbe = new Lazy<CSharpCompilation>(
            () => Il2CppSymbols.CreatePrivateMetadataProbe(compilation),
            LazyThreadSafetyMode.ExecutionAndPublication);

        var existingInlinedKeys = new HashSet<(string SourceType, string TargetMember)>(
            results
                .Where(static d =>
                    string.Equals(d.RuleId, RuleIds.Sptil008InlinedTarget, StringComparison.Ordinal) &&
                    !string.IsNullOrWhiteSpace(d.SourceType))
                .Select(static d => (d.SourceType!, d.TargetMember ?? string.Empty)));

        var visitedTypes = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        CollectAllSourceClasses(compilation.Assembly.GlobalNamespace, visitedTypes);

        foreach (var namedType in visitedTypes)
        {
            var isModulePatch = Il2CppSymbols.InheritsModulePatch(namedType);
            if (isModulePatch)
            {
                if (namedType.IsAbstract)
                {
                    continue;
                }

                AnalyzeModulePatchType(
                    compilation,
                    project,
                    namedType,
                    universe,
                    lazyPrivateProbe,
                    existingInlinedKeys,
                    results,
                    accumulator);
                continue;
            }

            AnalyzeHarmonyPatchType(
                compilation,
                project,
                namedType,
                universe,
                lazyPrivateProbe,
                existingInlinedKeys,
                results,
                accumulator);
        }

        // Imperative Harmony.Patch(...) calls across all source trees
        AnalyzeImperativeHarmonyPatchCalls(
            compilation,
            project,
            universe,
            lazyPrivateProbe,
            existingInlinedKeys,
            results,
            accumulator);
    }

    private static void CollectAllSourceClasses(INamespaceSymbol ns, HashSet<INamedTypeSymbol> results)
    {
        foreach (var type in ns.GetTypeMembers())
        {
            CollectNestedClasses(type, results);
        }

        foreach (var childNs in ns.GetNamespaceMembers())
        {
            CollectAllSourceClasses(childNs, results);
        }
    }

    private static void CollectNestedClasses(INamedTypeSymbol type, HashSet<INamedTypeSymbol> results)
    {
        if (type.TypeKind == TypeKind.Class && !type.IsImplicitlyDeclared && !type.DeclaringSyntaxReferences.IsEmpty)
        {
            results.Add(type);
        }

        foreach (var nested in type.GetTypeMembers())
        {
            CollectNestedClasses(nested, results);
        }
    }

    private static void AnalyzeModulePatchType(
        CSharpCompilation compilation,
        ProjectHealthAnalyzer.DiscoveredProject project,
        INamedTypeSymbol namedType,
        InteropUniverse universe,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        HashSet<(string SourceType, string TargetMember)> existingInlinedKeys,
        List<DoctorDiagnostic> results,
        UnbuiltPatchSummaryAccumulator accumulator)
    {
        var getTargetMethod = HarmonyPatchSafetyAnalyzer.FindDeclaredGetTargetMethod(namedType);
        Location? providerLocOverride = null;
        if (getTargetMethod is null)
        {
            getTargetMethod = HarmonyPatchSafetyAnalyzer.FindInheritedGetTargetMethod(namedType);
            if (getTargetMethod is null)
            {
                return;
            }

            providerLocOverride = Il2CppSymbols.GetPrimaryLocation(namedType);
        }

        if (!PatchTargetResolver.TryGetOperationForMethodSymbol(compilation, getTargetMethod, out var targetBlocks))
        {
            return;
        }

        var (sameClassMethods, sameClassInitializers) = CollectClassOperations(compilation, namedType);
        if (!SymbolEqualityComparer.Default.Equals(getTargetMethod.ContainingType, namedType))
        {
            var (baseMethods, baseInits) = CollectClassOperations(compilation, getTargetMethod.ContainingType);
            foreach (var kv in baseMethods) sameClassMethods.TryAdd(kv.Key, kv.Value);
            foreach (var kv in baseInits) sameClassInitializers.TryAdd(kv.Key, kv.Value);
        }

        var target = PatchTargetResolver.ResolveFromMethodBody(
            compilation,
            lazyPrivateProbe,
            getTargetMethod,
            targetBlocks,
            sameClassMethods,
            sameClassInitializers,
            concretePatchType: namedType,
            overrideProviderLocation: providerLocOverride);

        var isReverseOnly = IsReverseOnlyPatchType(namedType);
        EvaluateResolvedOrDynamicTarget(
            project,
            namedType.ToDisplayString(),
            getTargetMethod.Name,
            target,
            targetBlocks,
            isReverseOnly,
            universe,
            existingInlinedKeys,
            results,
            accumulator);
    }

    private static void AnalyzeHarmonyPatchType(
        CSharpCompilation compilation,
        ProjectHealthAnalyzer.DiscoveredProject project,
        INamedTypeSymbol namedType,
        InteropUniverse universe,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        HashSet<(string SourceType, string TargetMember)> existingInlinedKeys,
        List<DoctorDiagnostic> results,
        UnbuiltPatchSummaryAccumulator accumulator)
    {
        var classHarmonyAttrs = CollectHarmonyPatchAttrs(namedType);
        var isClassReverse = HasReversePatchAttr(namedType);
        IMethodSymbol? harmonyTargetMethod = null;
        IMethodSymbol? harmonyTargetMethods = null;
        var hasMethodLevelPatch = false;

        foreach (var member in namedType.GetMembers())
        {
            if (member is not IMethodSymbol method || method.IsImplicitlyDeclared)
            {
                continue;
            }

            var methodAttrs = CollectHarmonyPatchAttrs(method);
            if (methodAttrs.Count > 0)
            {
                hasMethodLevelPatch = true;
                var combined = new List<AttributeData>(methodAttrs.Count + classHarmonyAttrs.Count);
                combined.AddRange(methodAttrs);
                combined.AddRange(classHarmonyAttrs);
                var loc = methodAttrs[0].ApplicationSyntaxReference?.GetSyntax().GetLocation()
                          ?? Il2CppSymbols.GetPrimaryLocation(method);
                var target = PatchTargetResolver.ResolveFromHarmonyAttributes(
                    compilation,
                    lazyPrivateProbe,
                    combined,
                    isMethodLevel: true,
                    loc,
                    CancellationToken.None);

                EvaluateResolvedOrDynamicTarget(
                    project,
                    namedType.ToDisplayString(),
                    method.Name,
                    target,
                    default,
                    isClassReverse || HasReversePatchAttr(method),
                    universe,
                    existingInlinedKeys,
                    results,
                    accumulator);
            }

            foreach (var attr in method.GetAttributes())
            {
                if (Il2CppSymbols.IsExactType(attr.AttributeClass, "HarmonyLib", "HarmonyTargetMethod"))
                {
                    harmonyTargetMethod = method;
                }
                else if (Il2CppSymbols.IsExactType(attr.AttributeClass, "HarmonyLib", "HarmonyTargetMethods"))
                {
                    harmonyTargetMethods = method;
                }
            }

            if (classHarmonyAttrs.Count > 0)
            {
                if (harmonyTargetMethod is null && string.Equals(method.Name, "TargetMethod", StringComparison.Ordinal))
                {
                    harmonyTargetMethod = method;
                }
                else if (harmonyTargetMethods is null && string.Equals(method.Name, "TargetMethods", StringComparison.Ordinal))
                {
                    harmonyTargetMethods = method;
                }
            }
        }

        if (harmonyTargetMethods is not null)
        {
            accumulator.TotalPatches++;
            accumulator.UnresolvedDynamicPatches++;
            var (filePath, line, column, endLine) = ExtractLocation(Il2CppSymbols.GetPrimaryLocation(harmonyTargetMethods), project.CsprojPath);
            results.Add(new DoctorDiagnostic(
                RuleId: RuleIds.UnresolvedDynamicTarget,
                Severity: DoctorSeverity.Info,
                Certainty: DiagnosticCertainty.ManualCheck,
                Message: $"Patch '{namedType.ToDisplayString()}.{harmonyTargetMethods.Name}' uses dynamic plural TargetMethods(); verify resolved targets in BepInEx/LogOutput.log at startup.",
                RecommendedFix: "Verify the dynamically resolved targets at runtime in BepInEx/LogOutput.log or inspect candidate methods with 'spt-il2cpp-doctor inspect'.",
                AssemblyName: project.AssemblyName,
                AssemblyPath: null,
                SourceType: namedType.ToDisplayString(),
                SourceMember: harmonyTargetMethods.Name,
                TargetAssembly: null,
                TargetType: null,
                TargetMember: null,
                FilePath: filePath,
                Line: line,
                Column: column,
                EndLine: endLine));
            return;
        }

        if (harmonyTargetMethod is not null &&
            PatchTargetResolver.TryGetOperationForMethodSymbol(compilation, harmonyTargetMethod, out var tmBlocks))
        {
            var (sameClassMethods, sameClassInitializers) = CollectClassOperations(compilation, namedType);
            var target = PatchTargetResolver.ResolveFromMethodBody(
                compilation,
                lazyPrivateProbe,
                harmonyTargetMethod,
                tmBlocks,
                sameClassMethods,
                sameClassInitializers,
                concretePatchType: namedType);
            EvaluateResolvedOrDynamicTarget(
                project,
                namedType.ToDisplayString(),
                harmonyTargetMethod.Name,
                target,
                tmBlocks,
                isClassReverse || IsReverseOnlyPatchType(namedType),
                universe,
                existingInlinedKeys,
                results,
                accumulator);
            return;
        }

        if (classHarmonyAttrs.Count > 0 && !hasMethodLevelPatch)
        {
            var loc = classHarmonyAttrs[0].ApplicationSyntaxReference?.GetSyntax().GetLocation()
                      ?? Il2CppSymbols.GetPrimaryLocation(namedType);
            var target = PatchTargetResolver.ResolveFromHarmonyAttributes(
                compilation,
                lazyPrivateProbe,
                classHarmonyAttrs,
                isMethodLevel: false,
                loc,
                CancellationToken.None);
            EvaluateResolvedOrDynamicTarget(
                project,
                namedType.ToDisplayString(),
                "[HarmonyPatch]",
                target,
                default,
                isClassReverse || IsReverseOnlyPatchType(namedType),
                universe,
                existingInlinedKeys,
                results,
                accumulator);
        }
    }

    private static void AnalyzeImperativeHarmonyPatchCalls(
        CSharpCompilation compilation,
        ProjectHealthAnalyzer.DiscoveredProject project,
        InteropUniverse universe,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        HashSet<(string SourceType, string TargetMember)> existingInlinedKeys,
        List<DoctorDiagnostic> results,
        UnbuiltPatchSummaryAccumulator accumulator)
    {
        foreach (var tree in compilation.SyntaxTrees)
        {
            if (tree.FilePath.StartsWith("<SptIl2CppDoctor.", StringComparison.Ordinal))
            {
                continue;
            }

            var root = tree.GetRoot();
            var hasPatchCall = false;
            foreach (var invSyntax in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                var nameText = invSyntax.Expression switch
                {
                    MemberAccessExpressionSyntax ma => ma.Name.Identifier.ValueText,
                    IdentifierNameSyntax id => id.Identifier.ValueText,
                    _ => null,
                };
                if (string.Equals(nameText, "Patch", StringComparison.Ordinal))
                {
                    hasPatchCall = true;
                    break;
                }
            }

            if (!hasPatchCall)
            {
                continue;
            }

            var semanticModel = compilation.GetSemanticModel(tree);
            foreach (var invSyntax in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (semanticModel.GetOperation(invSyntax) is not IInvocationOperation invOp)
                {
                    continue;
                }

                var method = invOp.TargetMethod;
                if (!string.Equals(method.Name, "Patch", StringComparison.Ordinal) ||
                    !Il2CppSymbols.IsExactType(method.ContainingType, "HarmonyLib", "Harmony"))
                {
                    continue;
                }

                IArgumentOperation? originalArg = null;
                foreach (var arg in invOp.Arguments)
                {
                    if (arg.Parameter is { Name: "original" } || (arg.Parameter is { Ordinal: 0 } && originalArg is null))
                    {
                        originalArg = arg;
                    }
                }

                if (originalArg is null)
                {
                    continue;
                }

                var enclosing = semanticModel.GetEnclosingSymbol(invSyntax.SpanStart);
                var enclosingType = enclosing?.ContainingType;

                // Skip SPT's own ModulePatch framework internals (e.g. ModulePatch.Enable calling _harmony.Patch(TargetMethod, ...))
                if (Il2CppSymbols.IsExactType(enclosingType, "SPTushonka.Reflection.Patching", "ModulePatch"))
                {
                    continue;
                }

                var target = PatchTargetResolver.ResolveExpressionInEnclosingBlock(
                    compilation,
                    lazyPrivateProbe,
                    originalArg.Value,
                    invSyntax.GetLocation(),
                    enclosingType);

                // Skip reusable helper wrappers taking MethodBase as a parameter (target is supplied by callers, not dynamically lost here)
                if (target.TargetType is null && IsParameterBackedExpression(originalArg.Value))
                {
                    continue;
                }

                var sourceTypeName = enclosingType?.ToDisplayString() ?? project.AssemblyName;
                var sourceMemberName = enclosing?.Name ?? "Patch";
                EvaluateResolvedOrDynamicTarget(
                    project,
                    sourceTypeName,
                    sourceMemberName,
                    target,
                    ImmutableArray.Create(originalArg.Value),
                    isReverseOnly: false,
                    universe,
                    existingInlinedKeys,
                    results,
                    accumulator);
            }
        }
    }

    private static bool IsParameterBackedExpression(IOperation operation)
    {
        var current = operation;
        while (current is IConversionOperation conv)
        {
            current = conv.Operand;
        }

        return current is IParameterReferenceOperation;
    }

    private static void EvaluateResolvedOrDynamicTarget(
        ProjectHealthAnalyzer.DiscoveredProject project,
        string sourceTypeName,
        string sourceMemberName,
        ResolvedPatchTarget target,
        ImmutableArray<IOperation> providerOps,
        bool isReverseOnly,
        InteropUniverse universe,
        HashSet<(string SourceType, string TargetMember)> existingInlinedKeys,
        List<DoctorDiagnostic> results,
        UnbuiltPatchSummaryAccumulator accumulator)
    {
        if (target.TargetType is null || target.TargetMethod is null)
        {
            if (target.IsUnresolvedDynamic && !ContainsErrorOrInvalidOperation(providerOps))
            {
                accumulator.TotalPatches++;
                accumulator.UnresolvedDynamicPatches++;
                var (filePath, line, column, endLine) = ExtractLocation(target.ProviderLocation, project.CsprojPath);
                results.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.UnresolvedDynamicTarget,
                    Severity: DoctorSeverity.Info,
                    Certainty: DiagnosticCertainty.ManualCheck,
                    Message: $"Patch '{sourceTypeName}.{sourceMemberName}' resolves its target dynamically and cannot be verified statically against MethodAddressToToken.db or .pdata.",
                    RecommendedFix: "Verify the dynamically resolved target in BepInEx/LogOutput.log at SPT 5.0 startup or inspect candidate methods with 'spt-il2cpp-doctor inspect'.",
                    AssemblyName: project.AssemblyName,
                    AssemblyPath: null,
                    SourceType: sourceTypeName,
                    SourceMember: sourceMemberName,
                    TargetAssembly: null,
                    TargetType: null,
                    TargetMember: null,
                    FilePath: filePath,
                    Line: line,
                    Column: column,
                    EndLine: endLine));
            }

            return;
        }

        if (!TryMapRoslynMethodToUniverse(universe, target.TargetType, target.TargetMethod, out var definingAsm, out var indexedType, out var indexedMethod))
        {
            return;
        }

        var backingKind = definingAsm.GetBackingKind(indexedMethod);
        var isIl2CppTarget =
            universe.GetAssemblyTier(definingAsm.ShortAssemblyName) == AssemblyOriginTier.Interop ||
            universe.IsIl2CppObjectType(indexedType) ||
            backingKind is Il2CppBackingKind.NativeMethod
                or Il2CppBackingKind.NativeInterfaceMethod
                or Il2CppBackingKind.FieldAccessor;

        accumulator.TotalPatches++;
        accumulator.ResolvedPatches++;

        if (!isIl2CppTarget || isReverseOnly)
        {
            return;
        }

        var (diagFile, diagLine, diagCol, diagEndLine) = ExtractLocation(target.ProviderLocation, project.CsprojPath);

        // 1. MethodAddressToToken.db -> SHARED_NATIVE_BODY (with [SharedBody] fallback)
        long targetRva = 0;
        var reportedSharedBody = false;
        if (universe.MethodAddressDb is { } db &&
            db.TryGetRva(definingAsm.ShortAssemblyName, indexedMethod.MetadataToken, out targetRva) &&
            targetRva > 0)
        {
            accumulator.MatchedMethodAddressDbPatches++;
            var sharedCount = db.GetSharedCount(targetRva);
            if (sharedCount > 1)
            {
                reportedSharedBody = true;
                var sharerNames = db.GetSharers(targetRva, maxResults: 5)
                    .Select(universe.FormatSharerDescription);
                results.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.SharedNativeBody,
                    Severity: DoctorSeverity.Warning,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: $"Target '{indexedType.FullName}.{indexedMethod.Name}' shares native RVA 0x{targetRva:X} with {sharedCount - 1} other method(s) ({string.Join(", ", sharerNames)}); a native detour intercepts all of them with mismatched arguments.",
                    RecommendedFix: "Patch a caller or callee that owns an unshared native body (Il2CppInterop 1.6.16+ SharedBodyGuard checks distinct class slots on Win64, not primitives, byref args, value-type 'this', Il2CppSystem.Object, generics, interfaces, or non-{1,2,4,8}B (>8B) struct return buffers).",
                    AssemblyName: project.AssemblyName,
                    AssemblyPath: null,
                    SourceType: sourceTypeName,
                    SourceMember: sourceMemberName,
                    TargetAssembly: definingAsm.ShortAssemblyName,
                    TargetType: indexedType.FullName,
                    TargetMember: indexedMethod.Name,
                    FilePath: diagFile,
                    Line: diagLine,
                    Column: diagCol,
                    EndLine: diagEndLine));
            }
        }

        if (!reportedSharedBody && indexedMethod.SharedBody is { Count: > 1 } sharedBodyAttr)
        {
            var sharerList = sharedBodyAttr.Methods.Count > 0
                ? string.Join(", ", sharedBodyAttr.Methods.Take(5))
                : $"{sharedBodyAttr.Count - 1} other method(s)";
            results.Add(new DoctorDiagnostic(
                RuleId: RuleIds.SharedNativeBody,
                Severity: DoctorSeverity.Warning,
                Certainty: DiagnosticCertainty.ConfirmedTrap,
                Message: $"Target '{indexedType.FullName}.{indexedMethod.Name}' carries [SharedBody] sharing a native body with {sharedBodyAttr.Count - 1} other method(s) ({sharerList}); a native detour intercepts all of them with mismatched arguments.",
                RecommendedFix: "Patch a caller or callee that owns an unshared native body (Il2CppInterop 1.6.16+ SharedBodyGuard checks distinct class slots on Win64, not primitives, byref args, value-type 'this', Il2CppSystem.Object, generics, interfaces, or non-{1,2,4,8}B (>8B) struct return buffers).",
                AssemblyName: project.AssemblyName,
                AssemblyPath: null,
                SourceType: sourceTypeName,
                SourceMember: sourceMemberName,
                TargetAssembly: definingAsm.ShortAssemblyName,
                TargetType: indexedType.FullName,
                TargetMember: indexedMethod.Name,
                FilePath: diagFile,
                Line: diagLine,
                Column: diagCol,
                EndLine: diagEndLine));
        }

        // 2. GameAssembly.dll .pdata unmarked leaf-function SPTIL008 fallback
        if (indexedMethod.InlinedInto is null &&
            targetRva > 0 &&
            universe.PdataIndex.IsAvailable &&
            !indexedMethod.IsConstructor &&
            !indexedMethod.IsVirtual &&
            !indexedMethod.IsAbstract &&
            indexedMethod.CallerCount == 0 &&
            !PatchSafetyAnalyzer.IsUnityEngineMessage(indexedMethod, universe) &&
            !universe.PdataIndex.Contains(targetRva) &&
            !existingInlinedKeys.Contains((sourceTypeName, indexedMethod.Name)))
        {
            existingInlinedKeys.Add((sourceTypeName, indexedMethod.Name));
            results.Add(new DoctorDiagnostic(
                RuleId: RuleIds.Sptil008InlinedTarget,
                Severity: DoctorSeverity.Warning,
                Certainty: DiagnosticCertainty.ConfirmedTrap,
                Message: $"Target '{indexedType.FullName}.{indexedMethod.Name}' (RVA 0x{targetRva:X}) has CallerCount(0) and no GameAssembly.dll .pdata unwind entry; native callers likely inlined this leaf function.",
                RecommendedFix: "Inspect callers with 'spt-il2cpp-doctor inspect' and patch a higher-level non-inlined EFT/game caller instead.",
                AssemblyName: project.AssemblyName,
                AssemblyPath: null,
                SourceType: sourceTypeName,
                SourceMember: sourceMemberName,
                TargetAssembly: definingAsm.ShortAssemblyName,
                TargetType: indexedType.FullName,
                TargetMember: indexedMethod.Name,
                FilePath: diagFile,
                Line: diagLine,
                Column: diagCol,
                EndLine: diagEndLine));
        }
    }

    private static bool TryMapRoslynMethodToUniverse(
        InteropUniverse universe,
        INamedTypeSymbol targetType,
        IMethodSymbol targetMethod,
        out InteropAssemblyIndex definingAsm,
        out IndexedType indexedType,
        out IndexedMethod indexedMethod)
    {
        definingAsm = null!;
        indexedType = null!;
        indexedMethod = null!;

        var typeFullName = Il2CppSymbols.BuildClrMetadataTypeName(targetType.OriginalDefinition);
        var asmHint = targetType.OriginalDefinition.ContainingAssembly?.Name;
        var resolvedType = universe.ResolveType(asmHint, typeFullName, out var resolvedAsm);
        if (resolvedType is null || resolvedAsm is null)
        {
            return false;
        }

        var methodName = targetMethod.MethodKind switch
        {
            MethodKind.Constructor => ".ctor",
            MethodKind.StaticConstructor => ".cctor",
            _ => targetMethod.MetadataName,
        };

        var candidates = resolvedType.FindMethods(methodName);
        if (candidates.Count == 0)
        {
            return false;
        }

        IndexedMethod? matched = null;
        if (candidates.Count == 1)
        {
            matched = candidates[0];
        }
        else
        {
            var expectedArity = targetMethod.OriginalDefinition.Arity;
            var expectedParams = targetMethod.OriginalDefinition.Parameters;
            foreach (var c in candidates)
            {
                if (c.GenericArity != expectedArity || c.Parameters.Count != expectedParams.Length)
                {
                    continue;
                }

                var allMatch = true;
                for (var i = 0; i < expectedParams.Length; i++)
                {
                    var expectedParamName = FormatRoslynTypeForUniverseMatch(expectedParams[i].Type);
                    var actualParamName = c.Parameters[i].Type.Kind == TypeSigKind.ByRef && c.Parameters[i].Type.ElementType is not null
                        ? c.Parameters[i].Type.ElementType!.FullName
                        : c.Parameters[i].Type.FullName;
                    if (!string.Equals(expectedParamName, actualParamName, StringComparison.Ordinal))
                    {
                        allMatch = false;
                        break;
                    }
                }

                if (allMatch)
                {
                    matched = c;
                    break;
                }
            }
        }

        if (matched is null)
        {
            return false;
        }

        definingAsm = resolvedAsm;
        indexedType = resolvedType;
        indexedMethod = matched;
        return true;
    }

    private static string FormatRoslynTypeForUniverseMatch(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol arr)
        {
            return FormatRoslynTypeForUniverseMatch(arr.ElementType) + "[]";
        }

        if (type is INamedTypeSymbol named)
        {
            return Il2CppSymbols.BuildClrMetadataTypeName(named.OriginalDefinition);
        }

        return type.MetadataName;
    }

    private static (ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> Methods, ConcurrentDictionary<ISymbol, IOperation> Initializers)
        CollectClassOperations(CSharpCompilation compilation, INamedTypeSymbol type)
    {
        var methods = new ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>>(SymbolEqualityComparer.Default);
        var inits = new ConcurrentDictionary<ISymbol, IOperation>(SymbolEqualityComparer.Default);

        foreach (var member in type.GetMembers())
        {
            if (member is IMethodSymbol m &&
                PatchTargetResolver.TryGetOperationForMethodSymbol(compilation, m, out var blocks))
            {
                methods[m.OriginalDefinition] = blocks;
            }
            else if (member is IFieldSymbol or IPropertySymbol)
            {
                foreach (var syntaxRef in member.DeclaringSyntaxReferences)
                {
                    var syntax = syntaxRef.GetSyntax();
                    if (!compilation.SyntaxTrees.Contains(syntax.SyntaxTree))
                    {
                        continue;
                    }

                    var sm = compilation.GetSemanticModel(syntax.SyntaxTree);
                    if (sm.GetOperation(syntax) is ISymbolInitializerOperation { Value: { } valOp })
                    {
                        inits[member.OriginalDefinition] = valOp;
                        break;
                    }
                }
            }
        }

        return (methods, inits);
    }

    private static List<AttributeData> CollectHarmonyPatchAttrs(ISymbol symbol)
    {
        var list = new List<AttributeData>();
        foreach (var attr in symbol.GetAttributes())
        {
            if (Il2CppSymbols.IsExactType(attr.AttributeClass, "HarmonyLib", "HarmonyPatch"))
            {
                list.Add(attr);
            }
        }

        return list;
    }

    private static bool HasReversePatchAttr(ISymbol symbol)
    {
        foreach (var attr in symbol.GetAttributes())
        {
            if (Il2CppSymbols.IsExactType(attr.AttributeClass, "HarmonyLib", "HarmonyReversePatch") ||
                Il2CppSymbols.IsExactType(attr.AttributeClass, "SPTushonka.Reflection.Patching", "PatchReverseAttribute"))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsReverseOnlyPatchType(INamedTypeSymbol namedType)
    {
        var anyHandler = false;
        var allReverse = true;
        foreach (var m in namedType.GetMembers().OfType<IMethodSymbol>())
        {
            if (m.IsImplicitlyDeclared || m.MethodKind != MethodKind.Ordinary)
            {
                continue;
            }

            foreach (var attr in m.GetAttributes())
            {
                var name = attr.AttributeClass?.Name;
                if (name is "PatchPrefixAttribute" or "PatchPostfixAttribute" or "PatchFinalizerAttribute" or
                    "HarmonyPrefix" or "HarmonyPrefixAttribute" or "HarmonyPostfix" or "HarmonyPostfixAttribute" or
                    "HarmonyFinalizer" or "HarmonyFinalizerAttribute")
                {
                    anyHandler = true;
                    allReverse = false;
                }
                else if (name is "PatchReverseAttribute" or "HarmonyReversePatch" or "HarmonyReversePatchAttribute")
                {
                    anyHandler = true;
                }
            }
        }

        return anyHandler && allReverse;
    }

    private static bool ContainsErrorOrInvalidOperation(ImmutableArray<IOperation> ops)
    {
        if (ops.IsDefaultOrEmpty)
        {
            return false;
        }

        foreach (var root in ops)
        {
            foreach (var op in root.DescendantsAndSelf())
            {
                if (op is IInvalidOperation)
                {
                    return true;
                }

                if (op.Type is { TypeKind: TypeKind.Error })
                {
                    return true;
                }

                if (op is ITypeOfOperation { TypeOperand.TypeKind: TypeKind.Error })
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static (string FilePath, int? Line, int? Column, int? EndLine) ExtractLocation(Location loc, string fallbackPath)
    {
        if (loc is null || !loc.IsInSource)
        {
            return (fallbackPath, null, null, null);
        }

        var lineSpan = loc.GetLineSpan();
        var filePath = string.IsNullOrWhiteSpace(lineSpan.Path) ? fallbackPath : lineSpan.Path;
        var startLine = lineSpan.StartLinePosition.Line + 1;
        var startCol = lineSpan.StartLinePosition.Character + 1;
        var endLine = lineSpan.EndLinePosition.Line + 1;
        return (filePath, startLine, startCol, endLine > startLine ? endLine : null);
    }
}
