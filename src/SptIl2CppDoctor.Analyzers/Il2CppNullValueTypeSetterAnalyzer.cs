using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace SptIl2CppDoctor.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class Il2CppNullValueTypeSetterAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(DiagnosticDescriptors.Sptil031NullValueTypeSetter);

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

            var deferOverlapping = CoexistencePolicy.ShouldDeferOverlappingRules(compilationContext);
            var lazyPrivateProbe = new Lazy<CSharpCompilation>(
                () => Il2CppSymbols.CreatePrivateMetadataProbe(compilationContext.Compilation),
                LazyThreadSafetyMode.ExecutionAndPublication);

            compilationContext.RegisterOperationAction(
                opContext => AnalyzeSimpleAssignment(opContext, lazyPrivateProbe, deferOverlapping),
                OperationKind.SimpleAssignment);
        });
    }

    private static void AnalyzeSimpleAssignment(
        OperationAnalysisContext context,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        bool deferOverlapping)
    {
        if (context.Operation is not ISimpleAssignmentOperation assignment)
        {
            return;
        }

        if (!TryClassifyNullOrDefaultValue(assignment.Value, out var isDefaultExpression))
        {
            return;
        }

        // In auto/defer mode, upstream SPT0103 hooks OperationKind.DefaultValue (default / default(T))
        // but misses literal null assignments; keep literal null active and defer default expressions.
        if (deferOverlapping && isDefaultExpression)
        {
            return;
        }

        if (assignment.Target is IPropertyReferenceOperation propRef)
        {
            var prop = propRef.Property;
            if (!IsIl2CppBoxedValueType(prop.Type, out var boxedValueType))
            {
                return;
            }

            // Case 1: Il2CppReferenceArray<T>[i] = null / Il2CppArrayBase<T>[i] = null
            if (prop.IsIndexer &&
                prop.ContainingType is { } indexerOwner &&
                IsIl2CppReferenceOrBaseArray(indexerOwner))
            {
                var literalKind = isDefaultExpression ? "default" : "null";
                var valueDisplay = boxedValueType
                    .WithNullableAnnotation(NullableAnnotation.NotAnnotated)
                    .ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
                var message =
                    $"Assigning '{literalKind}' to '{indexerOwner.Name}[...]' (element type '{valueDisplay}') throws NullReferenceException at runtime because Il2CppReferenceArray<T>.StoreValue rejects IntPtr.Zero for Il2CppSystem.ValueType elements; assign 'new {valueDisplay}()' instead";

                context.ReportDiagnostic(
                    Diagnostic.Create(
                        DiagnosticDescriptors.Sptil031NullValueTypeSetter,
                        assignment.Value.Syntax.GetLocation(),
                        message));
                return;
            }

            // Case 2: Instance [FieldAccessor] / NativeFieldInfoPtr_* / NativeFieldOffset_* property setter on Il2CppObjectBase.
            // Closed static [FieldAccessor] setters call Il2CppValueTypeToPtr and safely zero-box (exempt).
            if (prop.IsStatic || prop.IsIndexer || prop.SetMethod is null || prop.ContainingType is null)
            {
                return;
            }

            if (!Il2CppSymbols.InheritsFrom(prop.ContainingType, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase") &&
                !Il2CppSymbols.IsExactType(prop.ContainingType, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase"))
            {
                return;
            }

            var resolvedOwner = Il2CppSymbols.ResolveTypeWithPrivateMembers(
                context.Compilation,
                lazyPrivateProbe.Value,
                prop.ContainingType);

            if (!IsGeneratedFieldAccessorProperty(resolvedOwner, prop))
            {
                return;
            }

            var kindLabel = isDefaultExpression ? "default" : "null";
            var typeDisplay = boxedValueType
                .WithNullableAnnotation(NullableAnnotation.NotAnnotated)
                .ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            var fieldMessage =
                $"Assigning '{kindLabel}' to IL2CPP field accessor '{prop.ContainingType.Name}.{prop.Name}' (type '{typeDisplay}') throws NullReferenceException at runtime because instance Il2CppSystem.ValueType field setters unbox via Il2CppObjectBaseToPtrNotNull; assign 'new {typeDisplay}()' instead";

            context.ReportDiagnostic(
                Diagnostic.Create(
                    DiagnosticDescriptors.Sptil031NullValueTypeSetter,
                    assignment.Value.Syntax.GetLocation(),
                    fieldMessage));
        }
    }

    internal static bool IsIl2CppBoxedValueType(ITypeSymbol? type, out INamedTypeSymbol boxedValueType)
    {
        if (type is INamedTypeSymbol { TypeKind: TypeKind.Class, IsAbstract: false } named &&
            Il2CppSymbols.InheritsFrom(named, "Il2CppSystem", "ValueType") &&
            !Il2CppSymbols.IsExactType(named.OriginalDefinition, "Il2CppSystem", "Enum") &&
            !Il2CppSymbols.InheritsFrom(named, "Il2CppSystem", "Enum"))
        {
            boxedValueType = named;
            return true;
        }

        boxedValueType = null!;
        return false;
    }

    private static bool IsIl2CppReferenceOrBaseArray(INamedTypeSymbol type)
    {
        var orig = type.OriginalDefinition;
        return Il2CppSymbols.IsExactType(orig, "Il2CppInterop.Runtime.InteropTypes.Arrays", "Il2CppReferenceArray`1") ||
               Il2CppSymbols.IsExactType(orig, "Il2CppInterop.Runtime.InteropTypes.Arrays", "Il2CppArrayBase`1");
    }

    private static bool TryClassifyNullOrDefaultValue(IOperation valueOp, out bool isDefaultExpression)
    {
        var current = valueOp;
        while (current is IConversionOperation { IsImplicit: true } conv)
        {
            current = conv.Operand;
        }

        if (current is IDefaultValueOperation)
        {
            isDefaultExpression = true;
            return true;
        }

        if (current is ILiteralOperation &&
            current.ConstantValue is { HasValue: true, Value: null })
        {
            isDefaultExpression = false;
            return true;
        }

        isDefaultExpression = false;
        return false;
    }

    private static bool IsGeneratedFieldAccessorProperty(INamedTypeSymbol resolvedOwner, IPropertySymbol property)
    {
        if (Il2CppSymbols.HasAttribute(property, "Il2CppInterop.Common.Attributes", "FieldAccessorAttribute"))
        {
            return true;
        }

        if (property.SetMethod is not null &&
            Il2CppSymbols.HasAttribute(property.SetMethod, "Il2CppInterop.Common.Attributes", "FieldAccessorAttribute"))
        {
            return true;
        }

        var nativeInfoName = "NativeFieldInfoPtr_" + property.Name;
        var nativeOffsetName = "NativeFieldOffset_" + property.Name;

        foreach (var member in resolvedOwner.GetMembers())
        {
            if (member is IFieldSymbol { IsStatic: true } field &&
                (string.Equals(field.Name, nativeInfoName, StringComparison.Ordinal) ||
                 string.Equals(field.Name, nativeOffsetName, StringComparison.Ordinal)))
            {
                return true;
            }

            if (member is IPropertySymbol candidateProp &&
                string.Equals(candidateProp.Name, property.Name, StringComparison.Ordinal) &&
                Il2CppSymbols.HasAttribute(candidateProp, "Il2CppInterop.Common.Attributes", "FieldAccessorAttribute"))
            {
                return true;
            }
        }

        return false;
    }
}
