using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace SptIl2CppDoctor.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NativeJsonModelAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(DiagnosticDescriptors.Sptil016NativeJsonPlainField);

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
        // In deferred mode, skip public fields/auto-properties on EFT.InventoryLogic.ItemTemplate subclasses
        // (covered by upstream SPT0302, which checks Public only), while keeping non-public JSON-attributed
        // members on ItemTemplate and all members on the remaining 7 EFT native-Newtonsoft model hierarchies.
        if (context.Symbol is not INamedTypeSymbol namedType ||
            !Il2CppSymbols.IsManagedIl2CppSubclass(namedType, context.Compilation) ||
            !Il2CppSymbols.TryFindNativeNewtonsoftModelBase(namedType, out var modelBase, excludeItemTemplate: false))
        {
            return;
        }

        var isItemTemplate = Il2CppSymbols.IsExactType(modelBase!.OriginalDefinition, "EFT.InventoryLogic", "ItemTemplate");
        var baseDisplay = modelBase.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);

        foreach (var member in namedType.GetMembers())
        {
            if (member is not IFieldSymbol field || field.IsStatic || field.IsConst)
            {
                continue;
            }

            if (field.IsImplicitlyDeclared)
            {
                if (field.AssociatedSymbol is not IPropertySymbol autoProperty)
                {
                    continue;
                }

                if (HasIgnoreOrHideAttribute(autoProperty) || HasIgnoreOrHideAttribute(field))
                {
                    continue;
                }

                if (deferOverlapping && isItemTemplate && autoProperty.DeclaredAccessibility == Accessibility.Public)
                {
                    continue;
                }

                if (autoProperty.DeclaredAccessibility != Accessibility.Public &&
                    !HasExplicitSerializationIncludeAttribute(autoProperty) &&
                    !HasExplicitSerializationIncludeAttribute(field))
                {
                    continue;
                }

                var propSuggestion = SuggestIl2CppFieldDeclaration(autoProperty.Type);
                var propTypeDisplay = autoProperty.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
                var propMessage =
                    $"Injected EFT model '{namedType.Name}' (inheriting '{baseDisplay}') declares C# auto-property '{namedType.Name}.{autoProperty.Name}' ('{propTypeDisplay}'), which EFT's native IL2CPP Newtonsoft.Json serializer ignores; replace it with an instance '{propSuggestion}' field";

                context.ReportDiagnostic(
                    Diagnostic.Create(
                        DiagnosticDescriptors.Sptil016NativeJsonPlainField,
                        Il2CppSymbols.GetPrimaryLocation(autoProperty),
                        propMessage));
                continue;
            }

            if (Il2CppSymbols.IsIl2CppExportedFieldWrapper(field.Type) ||
                HasIgnoreOrHideAttribute(field))
            {
                continue;
            }

            if (deferOverlapping && isItemTemplate && field.DeclaredAccessibility == Accessibility.Public)
            {
                continue;
            }

            if (field.DeclaredAccessibility != Accessibility.Public &&
                !HasExplicitSerializationIncludeAttribute(field))
            {
                continue;
            }

            var fieldSuggestion = SuggestIl2CppFieldDeclaration(field.Type);
            var fieldTypeDisplay = field.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            var fieldMessage =
                $"Injected EFT model '{namedType.Name}' (inheriting '{baseDisplay}') declares plain C# field '{namedType.Name}.{field.Name}' ('{fieldTypeDisplay}'), which EFT's native IL2CPP Newtonsoft.Json serializer ignores; declare 'public {fieldSuggestion} {field.Name};' instead";

            context.ReportDiagnostic(
                Diagnostic.Create(
                    DiagnosticDescriptors.Sptil016NativeJsonPlainField,
                    Il2CppSymbols.GetPrimaryLocation(field),
                    fieldMessage));
        }
    }

    private static bool HasIgnoreOrHideAttribute(ISymbol symbol)
    {
        foreach (var attribute in symbol.GetAttributes())
        {
            var attrClass = attribute.AttributeClass;
            if (attrClass is null || attrClass.TypeKind == TypeKind.Error)
            {
                continue;
            }

            if (Il2CppSymbols.IsExactType(attrClass, "Il2CppInterop.Runtime.Attributes", "HideFromIl2CppAttribute") ||
                Il2CppSymbols.IsExactType(attrClass, "System", "NonSerializedAttribute") ||
                Il2CppSymbols.IsExactType(attrClass, "System.Text.Json.Serialization", "JsonIgnoreAttribute") ||
                Il2CppSymbols.IsExactType(attrClass, "Newtonsoft.Json", "JsonIgnoreAttribute"))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasExplicitSerializationIncludeAttribute(ISymbol symbol)
    {
        foreach (var attribute in symbol.GetAttributes())
        {
            var attrClass = attribute.AttributeClass;
            if (attrClass is null || attrClass.TypeKind == TypeKind.Error)
            {
                continue;
            }

            if (Il2CppSymbols.IsExactType(attrClass, "System.Text.Json.Serialization", "JsonPropertyNameAttribute") ||
                Il2CppSymbols.IsExactType(attrClass, "System.Text.Json.Serialization", "JsonIncludeAttribute") ||
                Il2CppSymbols.IsExactType(attrClass, "Newtonsoft.Json", "JsonPropertyAttribute") ||
                Il2CppSymbols.IsExactType(attrClass, "System.Runtime.Serialization", "DataMemberAttribute") ||
                Il2CppSymbols.IsExactType(attrClass, "UnityEngine", "SerializeField"))
            {
                return true;
            }
        }

        return false;
    }

    private static string SuggestIl2CppFieldDeclaration(ITypeSymbol type)
    {
        if (type.SpecialType == SpecialType.System_String)
        {
            return "Il2CppStringField";
        }

        if (type.IsValueType)
        {
            var valDisplay = type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            return $"Il2CppValueField<{valDisplay}>";
        }

        if (type is IArrayTypeSymbol arrayType)
        {
            if (arrayType.ElementType.SpecialType == SpecialType.System_String)
            {
                return "Il2CppReferenceField<Il2CppStringArray>";
            }

            var elemDisplay = arrayType.ElementType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            return arrayType.ElementType.IsValueType
                ? $"Il2CppReferenceField<Il2CppStructArray<{elemDisplay}>>"
                : $"Il2CppReferenceField<Il2CppReferenceArray<{elemDisplay}>>";
        }

        var refDisplay = type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        return $"Il2CppReferenceField<{refDisplay}>";
    }
}
