using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace SptIl2CppDoctor.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class Il2CppUnusedMemberSuppressor : DiagnosticSuppressor
{
    private static readonly ImmutableHashSet<string> SptPatchHandlerAttributeNames =
        ImmutableHashSet.Create(
            StringComparer.Ordinal,
            "PatchPrefixAttribute",
            "PatchPostfixAttribute",
            "PatchFinalizerAttribute",
            "PatchReverseAttribute");

    private static readonly ImmutableHashSet<string> ZeroArgVoidUnityMessages =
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
            "OnDisable",
            "Reset",
            "OnApplicationQuit",
            "OnBecameVisible",
            "OnBecameInvisible",
            "OnBeforeTransformParentChanged",
            "OnTransformParentChanged",
            "OnTransformChildrenChanged",
            "OnRectTransformDimensionsChange",
            "OnCanvasGroupChanged",
            "OnCanvasHierarchyChanged",
            "OnValidate",
            "OnDrawGizmos",
            "OnDrawGizmosSelected",
            "OnPostRender",
            "OnPreCull",
            "OnPreRender",
            "OnWillRenderObject",
            "OnMouseDown",
            "OnMouseDrag",
            "OnMouseEnter",
            "OnMouseExit",
            "OnMouseOver",
            "OnMouseUp",
            "OnMouseUpAsButton",
            "OnParticleSystemStopped",
            "OnAnimatorMove");

    private static readonly ImmutableHashSet<string> ZeroArgCoroutineUnityMessages =
        ImmutableHashSet.Create(
            StringComparer.Ordinal,
            "Start",
            "OnBecameVisible",
            "OnMouseDown",
            "OnMouseUp",
            "OnMouseUpAsButton");

    private static readonly ImmutableHashSet<string> OneArgCoroutineUnityMessages =
        ImmutableHashSet.Create(
            StringComparer.Ordinal,
            "OnTriggerEnter",
            "OnTriggerExit",
            "OnTriggerStay",
            "OnCollisionEnter",
            "OnCollisionExit",
            "OnCollisionStay",
            "OnTriggerEnter2D",
            "OnTriggerExit2D",
            "OnTriggerStay2D",
            "OnCollisionEnter2D",
            "OnCollisionExit2D",
            "OnCollisionStay2D",
            "OnControllerColliderHit",
            "OnApplicationFocus",
            "OnApplicationPause",
            "OnParticleCollision");

    public override ImmutableArray<SuppressionDescriptor> SupportedSuppressions =>
        ImmutableArray.Create(DiagnosticDescriptors.Sptsup02SuppressIde0051OnIl2CppCallbacks);

    public override void ReportSuppressions(SuppressionAnalysisContext context)
    {
        if (!Il2CppSymbols.ReferencesBepInExIl2Cpp(context.Compilation))
        {
            return;
        }

        foreach (var diagnostic in context.ReportedDiagnostics)
        {
            var syntaxTree = diagnostic.Location.SourceTree;
            if (syntaxTree is null)
            {
                continue;
            }

            var span = diagnostic.Location.SourceSpan;
            var root = syntaxTree.GetRoot(context.CancellationToken);
            var node = root.FindNode(span, getInnermostNodeForTie: true);

            if (node.FirstAncestorOrSelf<LocalFunctionStatementSyntax>() is not null)
            {
                continue;
            }

            var methodDecl = node.FirstAncestorOrSelf<MethodDeclarationSyntax>();
            if (methodDecl is null)
            {
                continue;
            }

            if ((methodDecl.Body is not null && methodDecl.Body.Span.Contains(span)) ||
                (methodDecl.ExpressionBody is not null && methodDecl.ExpressionBody.Span.Contains(span)))
            {
                continue;
            }

            var semanticModel = context.GetSemanticModel(syntaxTree);
            if (semanticModel.GetDeclaredSymbol(methodDecl, context.CancellationToken) is not IMethodSymbol methodSymbol)
            {
                continue;
            }

            if (HasSptPatchHandlerAttribute(methodSymbol) || IsInjectedIl2CppUnityMessage(methodSymbol))
            {
                context.ReportSuppression(
                    Suppression.Create(
                        DiagnosticDescriptors.Sptsup02SuppressIde0051OnIl2CppCallbacks,
                        diagnostic));
            }
        }
    }

    private static bool HasSptPatchHandlerAttribute(IMethodSymbol method)
    {
        foreach (var attribute in method.GetAttributes())
        {
            var attrClass = attribute.AttributeClass;
            if (attrClass is null ||
                attrClass.TypeKind == TypeKind.Error ||
                !SptPatchHandlerAttributeNames.Contains(attrClass.MetadataName))
            {
                continue;
            }

            if (Il2CppSymbols.HasFullNamespace(attrClass.ContainingNamespace, "SPTushonka.Reflection.Patching") ||
                Il2CppSymbols.HasFullNamespace(attrClass.ContainingNamespace, "SPT.Reflection.Patching"))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsInjectedIl2CppUnityMessage(IMethodSymbol method)
    {
        if (method.MethodKind != MethodKind.Ordinary ||
            method.IsStatic ||
            method.IsGenericMethod ||
            !Il2CppSymbols.InheritsFrom(method.ContainingType, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase") ||
            Il2CppSymbols.HasAttribute(method, "Il2CppInterop.Runtime.Attributes", "HideFromIl2CppAttribute"))
        {
            return false;
        }

        var paramCount = method.Parameters.Length;
        if (paramCount == 0)
        {
            if (method.ReturnsVoid)
            {
                return ZeroArgVoidUnityMessages.Contains(method.Name);
            }

            return ZeroArgCoroutineUnityMessages.Contains(method.Name) &&
                   Il2CppSymbols.IsEnumeratorType(method.ReturnType);
        }

        if (paramCount == 1)
        {
            var validReturn =
                method.ReturnsVoid ||
                (OneArgCoroutineUnityMessages.Contains(method.Name) &&
                 Il2CppSymbols.IsEnumeratorType(method.ReturnType));
            if (!validReturn)
            {
                return false;
            }

            var paramType = method.Parameters[0].Type;
            return method.Name switch
            {
                "OnApplicationFocus" or "OnApplicationPause" => paramType.SpecialType == SpecialType.System_Boolean,
                "OnAnimatorIK" => paramType.SpecialType == SpecialType.System_Int32,
                "OnTriggerEnter" or "OnTriggerExit" or "OnTriggerStay" =>
                    Il2CppSymbols.IsExactType(paramType, "UnityEngine", "Collider"),
                "OnCollisionEnter" or "OnCollisionExit" or "OnCollisionStay" =>
                    Il2CppSymbols.IsExactType(paramType, "UnityEngine", "Collision"),
                "OnTriggerEnter2D" or "OnTriggerExit2D" or "OnTriggerStay2D" =>
                    Il2CppSymbols.IsExactType(paramType, "UnityEngine", "Collider2D"),
                "OnCollisionEnter2D" or "OnCollisionExit2D" or "OnCollisionStay2D" =>
                    Il2CppSymbols.IsExactType(paramType, "UnityEngine", "Collision2D"),
                "OnControllerColliderHit" =>
                    Il2CppSymbols.IsExactType(paramType, "UnityEngine", "ControllerColliderHit"),
                "OnParticleCollision" =>
                    Il2CppSymbols.IsExactType(paramType, "UnityEngine", "GameObject"),
                _ => false,
            };
        }

        if (paramCount == 2 && method.ReturnsVoid)
        {
            var first = method.Parameters[0].Type;
            var second = method.Parameters[1].Type;
            return method.Name switch
            {
                "OnAudioFilterRead" =>
                    first is INamedTypeSymbol { TypeArguments.Length: 1 } structArray &&
                    Il2CppSymbols.IsExactType(structArray.OriginalDefinition, "Il2CppInterop.Runtime.InteropTypes.Arrays", "Il2CppStructArray`1") &&
                    structArray.TypeArguments[0].SpecialType == SpecialType.System_Single &&
                    second.SpecialType == SpecialType.System_Int32,
                "OnRenderImage" =>
                    Il2CppSymbols.IsExactType(first, "UnityEngine", "RenderTexture") &&
                    Il2CppSymbols.IsExactType(second, "UnityEngine", "RenderTexture"),
                _ => false,
            };
        }

        return false;
    }
}
