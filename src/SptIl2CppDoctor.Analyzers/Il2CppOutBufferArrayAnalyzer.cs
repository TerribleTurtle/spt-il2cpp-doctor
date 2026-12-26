using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace SptIl2CppDoctor.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class Il2CppOutBufferArrayAnalyzer : DiagnosticAnalyzer
{
    private const string Il2CppArraysNamespace = "Il2CppInterop.Runtime.InteropTypes.Arrays";

    private static readonly (string Namespace, string TypeName, string MethodName)[] CuratedUnityOutBufferMethods =
    {
        ("UnityEngine", "GeometryUtility", "CalculateFrustumPlanes"),
        ("UnityEngine", "RectTransform", "GetWorldCorners"),
        ("UnityEngine", "RectTransform", "GetLocalCorners"),
        ("UnityEngine", "AudioClip", "GetData"),
        ("UnityEngine", "LineRenderer", "GetPositions"),
        ("UnityEngine", "TrailRenderer", "GetPositions"),
        ("UnityEngine", "ParticleSystem", "GetParticles"),
        ("UnityEngine", "Collision", "GetContacts"),
        ("UnityEngine", "Collision2D", "GetContacts"),
        ("UnityEngine", "Collider2D", "GetContacts"),
        ("UnityEngine", "Rigidbody2D", "GetContacts"),
        ("UnityEngine", "AudioSource", "GetOutputData"),
        ("UnityEngine", "AudioSource", "GetSpectrumData"),
        ("UnityEngine", "AudioListener", "GetOutputData"),
        ("UnityEngine", "AudioListener", "GetSpectrumData"),
        ("UnityEngine", "Camera", "CalculateFrustumCorners"),
    };

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(DiagnosticDescriptors.Sptil026ManagedArrayOutBuffer);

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

            compilationContext.RegisterOperationAction(
                AnalyzeInvocation,
                OperationKind.Invocation);
        });
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context)
    {
        var invocation = (IInvocationOperation)context.Operation;
        var method = invocation.TargetMethod;
        if (method is null || !IsMutatingOutBufferMethod(method))
        {
            return;
        }

        foreach (var argument in invocation.Arguments)
        {
            if (argument.IsImplicit)
            {
                continue;
            }

            var parameterType = argument.Parameter?.Type;
            if (!IsIl2CppArrayWrapperType(parameterType))
            {
                continue;
            }

            if (!TryGetImplicitManagedArrayConversion(argument.Value, out var sourceArrayType, out var targetIl2CppArrayType))
            {
                continue;
            }

            var sourceDisplay = sourceArrayType!.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
            var targetDisplay = targetIl2CppArrayType!.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
            var targetMethodDisplay = $"{method.ContainingType?.Name}.{method.Name}";

            var message =
                $"Passing managed '{sourceDisplay}' to '{targetMethodDisplay}' implicitly allocates a throwaway '{targetDisplay}' with zero copy-back, leaving the managed array silently zero-filled; allocate and pass '{targetDisplay}' directly instead";

            context.ReportDiagnostic(
                Diagnostic.Create(
                    DiagnosticDescriptors.Sptil026ManagedArrayOutBuffer,
                    argument.Syntax.GetLocation(),
                    message));
        }
    }

    private static bool IsMutatingOutBufferMethod(IMethodSymbol method)
    {
        if (method.Name.IndexOf("NonAlloc", StringComparison.Ordinal) >= 0)
        {
            return !HasMutableCollectionOutBufferParameter(method);
        }

        var containingType = method.ContainingType;
        if (containingType is null || containingType.TypeKind == TypeKind.Error)
        {
            return false;
        }

        for (var i = 0; i < CuratedUnityOutBufferMethods.Length; i++)
        {
            var entry = CuratedUnityOutBufferMethods[i];
            if (string.Equals(method.Name, entry.MethodName, StringComparison.Ordinal) &&
                Il2CppSymbols.IsExactType(containingType.OriginalDefinition, entry.Namespace, entry.TypeName))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasMutableCollectionOutBufferParameter(IMethodSymbol method)
    {
        for (var i = 0; i < method.Parameters.Length; i++)
        {
            if (method.Parameters[i].Type is not INamedTypeSymbol paramType || paramType.TypeKind == TypeKind.Error)
            {
                continue;
            }

            var original = paramType.OriginalDefinition;
            if (Il2CppSymbols.IsExactType(original, "Il2CppSystem.Collections.Generic", "List`1") ||
                Il2CppSymbols.IsExactType(original, "Il2CppSystem.Collections.Generic", "IList`1") ||
                Il2CppSymbols.IsExactType(original, "Il2CppSystem.Collections.Generic", "ICollection`1") ||
                Il2CppSymbols.IsExactType(original, "Il2CppSystem.Collections.Generic", "HashSet`1") ||
                Il2CppSymbols.IsExactType(original, "Il2CppSystem.Collections", "IList") ||
                Il2CppSymbols.IsExactType(original, "System.Collections.Generic", "List`1") ||
                Il2CppSymbols.IsExactType(original, "System.Collections.Generic", "IList`1") ||
                Il2CppSymbols.IsExactType(original, "System.Collections.Generic", "ICollection`1") ||
                Il2CppSymbols.IsExactType(original, "System.Collections.Generic", "HashSet`1") ||
                Il2CppSymbols.IsExactType(original, "System.Collections", "IList"))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsIl2CppArrayWrapperType(ITypeSymbol? type)
    {
        if (type is not INamedTypeSymbol namedType || namedType.TypeKind == TypeKind.Error)
        {
            return false;
        }

        var original = namedType.OriginalDefinition;
        return Il2CppSymbols.IsExactType(original, Il2CppArraysNamespace, "Il2CppStructArray`1") ||
               Il2CppSymbols.IsExactType(original, Il2CppArraysNamespace, "Il2CppReferenceArray`1") ||
               Il2CppSymbols.IsExactType(original, Il2CppArraysNamespace, "Il2CppStringArray") ||
               Il2CppSymbols.IsExactType(original, Il2CppArraysNamespace, "Il2CppArrayBase`1");
    }

    private static bool TryGetImplicitManagedArrayConversion(
        IOperation? value,
        out IArrayTypeSymbol? sourceArrayType,
        out ITypeSymbol? targetIl2CppArrayType)
    {
        var current = value;
        while (current is IConversionOperation { IsImplicit: true } outerConv && !outerConv.Conversion.IsUserDefined)
        {
            current = outerConv.Operand;
        }

        if (current is IConversionOperation { IsImplicit: true } implicitConv &&
            implicitConv.Conversion.IsUserDefined &&
            implicitConv.Operand?.Type is IArrayTypeSymbol arrayType &&
            IsIl2CppArrayWrapperType(implicitConv.Type))
        {
            sourceArrayType = arrayType;
            targetIl2CppArrayType = implicitConv.Type;
            return true;
        }

        sourceArrayType = null;
        targetIl2CppArrayType = null;
        return false;
    }
}
