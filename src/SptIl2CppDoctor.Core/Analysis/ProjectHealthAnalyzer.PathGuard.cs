using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SptIl2CppDoctor.Core.Analysis;

public static partial class ProjectHealthAnalyzer
{
    private static bool IsGuardedSptRuntimeDataPath(
        string legacyFolder,
        string text,
        int matchIndex,
        ExpressionSyntax? astNode,
        HashSet<int>? sptRuntimeHolePositions)
    {
        if (!legacyFolder.Equals("SPT_Data", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (IsImmediatelyPrecededBySptRuntimeInText(text, matchIndex))
        {
            return true;
        }

        if (sptRuntimeHolePositions is not null && matchIndex > 0)
        {
            var sepStart = matchIndex;
            while (sepStart > 0 && text[sepStart - 1] is '/' or '\\')
            {
                sepStart--;
            }

            if (sepStart < matchIndex && sepStart > 0 && sptRuntimeHolePositions.Contains(sepStart - 1))
            {
                return true;
            }
        }

        if (astNode is not null)
        {
            if (IsLeadingPathSegmentAt(text, matchIndex) &&
                IsPrecededBySptRuntimeInPathExpression(astNode, hasLeadingSeparator: matchIndex > 0))
            {
                return true;
            }

            if (IsLegacyFallbackAfterSptRuntimeInCollection(astNode))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsImmediatelyPrecededBySptRuntimeInText(string text, int matchIndex)
    {
        if (matchIndex <= 0)
        {
            return false;
        }

        var end = matchIndex;
        while (end > 0 && text[end - 1] is '/' or '\\')
        {
            end--;
        }

        if (end == matchIndex)
        {
            return false;
        }

        const string runtimeSeg = "SPT_Runtime";
        if (end < runtimeSeg.Length)
        {
            return false;
        }

        var start = end - runtimeSeg.Length;
        if (!text.AsSpan(start, runtimeSeg.Length).Equals(runtimeSeg, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return start == 0 || text[start - 1] is '/' or '\\' or '"' or '\'' or ' ' or '\t' or '\r' or '\n';
    }

    private static bool IsLeadingPathSegmentAt(string text, int matchIndex)
    {
        for (var i = 0; i < matchIndex; i++)
        {
            if (text[i] is not ('/' or '\\'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsPrecededBySptRuntimeInPathExpression(ExpressionSyntax node, bool hasLeadingSeparator)
    {
        var unwrapped = UnwrapParentheses(node);

        if (FindOutermostEnclosingPathCombine(unwrapped) is { } outerCombine)
        {
            var segments = new List<ExpressionSyntax>();
            FlattenPathCombineSegments(outerCombine, segments);
            var idx = segments.IndexOf(unwrapped);
            if (idx > 0 && ExpressionEndsWithSptRuntimeSegment(segments[idx - 1]))
            {
                return true;
            }
        }

        if (FindOutermostEnclosingAddExpression(unwrapped) is { } outerAdd)
        {
            var terms = new List<ExpressionSyntax>();
            FlattenAddTerms(outerAdd, terms);
            var idx = terms.IndexOf(unwrapped);
            if (idx > 0)
            {
                if (ExpressionEndsWithSptRuntimeAndTrailingSeparator(terms[idx - 1]) ||
                    (hasLeadingSeparator && ExpressionEndsWithSptRuntimeSegment(terms[idx - 1])))
                {
                    return true;
                }

                if (idx > 1 &&
                    IsDirectorySeparatorExpression(terms[idx - 1]) &&
                    ExpressionEndsWithSptRuntimeSegment(terms[idx - 2]))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static InvocationExpressionSyntax? FindOutermostEnclosingPathCombine(ExpressionSyntax node)
    {
        InvocationExpressionSyntax? found = null;
        SyntaxNode? current = node;

        while (current?.Parent is { } parent)
        {
            if (parent is ParenthesizedExpressionSyntax)
            {
                current = parent;
                continue;
            }

            if (parent is InitializerExpressionSyntax init &&
                init.Parent is ArrayCreationExpressionSyntax or ImplicitArrayCreationExpressionSyntax &&
                init.Parent.Parent is ArgumentSyntax arrArg &&
                arrArg.Parent is ArgumentListSyntax { Arguments.Count: 1 } arrArgList &&
                arrArgList.Parent is InvocationExpressionSyntax arrInv &&
                IsPathCombineOrJoinInvocation(arrInv))
            {
                found = arrInv;
                current = arrInv;
                continue;
            }

            if (parent is ExpressionElementSyntax exprElem &&
                exprElem.Parent is CollectionExpressionSyntax coll &&
                coll.Parent is ArgumentSyntax collArg &&
                collArg.Parent is ArgumentListSyntax { Arguments.Count: 1 } collArgList &&
                collArgList.Parent is InvocationExpressionSyntax collInv &&
                IsPathCombineOrJoinInvocation(collInv))
            {
                found = collInv;
                current = collInv;
                continue;
            }

            if (parent is ArgumentSyntax arg &&
                arg.Parent is ArgumentListSyntax argList &&
                argList.Parent is InvocationExpressionSyntax inv &&
                IsPathCombineOrJoinInvocation(inv))
            {
                found = inv;
                current = inv;
                continue;
            }

            break;
        }

        return found;
    }

    private static void FlattenPathCombineSegments(ExpressionSyntax expression, List<ExpressionSyntax> segments)
    {
        var unwrapped = UnwrapParentheses(expression);
        if (unwrapped is InvocationExpressionSyntax inv && IsPathCombineOrJoinInvocation(inv))
        {
            var args = inv.ArgumentList.Arguments;
            if (args.Count == 1)
            {
                var singleArg = UnwrapParentheses(args[0].Expression);
                if (singleArg is ArrayCreationExpressionSyntax { Initializer: { } arrInit })
                {
                    foreach (var item in arrInit.Expressions)
                    {
                        FlattenPathCombineSegments(item, segments);
                    }
                    return;
                }

                if (singleArg is ImplicitArrayCreationExpressionSyntax { Initializer: { } impInit })
                {
                    foreach (var item in impInit.Expressions)
                    {
                        FlattenPathCombineSegments(item, segments);
                    }
                    return;
                }

                if (singleArg is CollectionExpressionSyntax coll)
                {
                    foreach (var elem in coll.Elements)
                    {
                        if (elem is ExpressionElementSyntax exprElem)
                        {
                            FlattenPathCombineSegments(exprElem.Expression, segments);
                        }
                    }
                    return;
                }
            }

            foreach (var arg in args)
            {
                FlattenPathCombineSegments(arg.Expression, segments);
            }
            return;
        }

        segments.Add(unwrapped);
    }

    private static bool IsPathCombineOrJoinInvocation(InvocationExpressionSyntax invocation)
    {
        if (invocation.Expression is not MemberAccessExpressionSyntax memberAccess)
        {
            return false;
        }

        var methodName = memberAccess.Name.Identifier.ValueText;
        if (methodName is not ("Combine" or "Join" or "TryJoin"))
        {
            return false;
        }

        var receiverText = memberAccess.Expression.ToString();
        return receiverText is "Path" or "System.IO.Path" or "global::System.IO.Path";
    }

    private static BinaryExpressionSyntax? FindOutermostEnclosingAddExpression(ExpressionSyntax node)
    {
        BinaryExpressionSyntax? found = null;
        SyntaxNode? current = node;
        while (current?.Parent is { } parent)
        {
            if (parent is ParenthesizedExpressionSyntax)
            {
                current = parent;
                continue;
            }

            if (parent is BinaryExpressionSyntax bin && bin.IsKind(SyntaxKind.AddExpression))
            {
                found = bin;
                current = bin;
                continue;
            }

            break;
        }

        return found;
    }

    private static void FlattenAddTerms(ExpressionSyntax expression, List<ExpressionSyntax> terms)
    {
        var unwrapped = UnwrapParentheses(expression);
        if (unwrapped is BinaryExpressionSyntax bin && bin.IsKind(SyntaxKind.AddExpression))
        {
            FlattenAddTerms(bin.Left, terms);
            FlattenAddTerms(bin.Right, terms);
            return;
        }

        terms.Add(unwrapped);
    }

    private static bool ExpressionEndsWithSptRuntimeSegment(ExpressionSyntax expression, int depth = 0)
    {
        var unwrapped = UnwrapParentheses(expression);
        if (TryExtractTrailingLiteralSegment(unwrapped, out var rawText))
        {
            var trimmed = rawText.TrimEnd('/', '\\');
            return EndsWithPathSegment(trimmed, "SPT_Runtime");
        }

        if (unwrapped is InvocationExpressionSyntax inv && IsPathCombineOrJoinInvocation(inv))
        {
            var inner = new List<ExpressionSyntax>();
            FlattenPathCombineSegments(inv, inner);
            return inner.Count > 0 && ExpressionEndsWithSptRuntimeSegment(inner[^1], depth + 1);
        }

        if (depth == 0 && unwrapped is IdentifierNameSyntax ident &&
            TryResolveSingleAssignedInitializer(ident, out var initializerExpr))
        {
            return ExpressionEndsWithSptRuntimeSegment(initializerExpr, depth: 1);
        }

        return false;
    }

    private static bool ExpressionEndsWithSptRuntimeAndTrailingSeparator(ExpressionSyntax expression)
    {
        var unwrapped = UnwrapParentheses(expression);
        if (!TryExtractTrailingLiteralSegment(unwrapped, out var rawText) ||
            rawText.Length == 0 ||
            rawText[^1] is not ('/' or '\\'))
        {
            return false;
        }

        return EndsWithPathSegment(rawText.TrimEnd('/', '\\'), "SPT_Runtime");
    }

    private static bool IsDirectorySeparatorExpression(ExpressionSyntax expression)
    {
        var unwrapped = UnwrapParentheses(expression);
        if (unwrapped is LiteralExpressionSyntax lit)
        {
            if (lit.IsKind(SyntaxKind.StringLiteralExpression) || lit.IsKind(SyntaxKind.Utf8StringLiteralExpression))
            {
                return lit.Token.ValueText is "/" or "\\";
            }

            if (lit.IsKind(SyntaxKind.CharacterLiteralExpression) && lit.Token.Value is char ch)
            {
                return ch is '/' or '\\';
            }
        }

        if (unwrapped is MemberAccessExpressionSyntax ma &&
            ma.Name.Identifier.ValueText is "DirectorySeparatorChar" or "AltDirectorySeparatorChar")
        {
            var recv = ma.Expression.ToString();
            return recv is "Path" or "System.IO.Path" or "global::System.IO.Path";
        }

        return false;
    }

    private static bool TryExtractTrailingLiteralSegment(ExpressionSyntax expression, out string text)
    {
        if (expression is LiteralExpressionSyntax lit &&
            (lit.IsKind(SyntaxKind.StringLiteralExpression) || lit.IsKind(SyntaxKind.Utf8StringLiteralExpression)))
        {
            text = lit.Token.ValueText;
            return true;
        }

        if (expression is InterpolatedStringExpressionSyntax interp &&
            interp.Contents.Count > 0 &&
            interp.Contents[^1] is InterpolatedStringTextSyntax lastText)
        {
            text = interp.Contents.Count == 1
                ? lastText.TextToken.ValueText
                : " " + lastText.TextToken.ValueText;
            return true;
        }

        text = string.Empty;
        return false;
    }

    private static bool EndsWithPathSegment(string trimmedPath, string expectedSegment)
    {
        if (trimmedPath.Length < expectedSegment.Length ||
            !trimmedPath.EndsWith(expectedSegment, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var boundaryIdx = trimmedPath.Length - expectedSegment.Length;
        return boundaryIdx == 0 || trimmedPath[boundaryIdx - 1] is '/' or '\\';
    }

    private static bool TryResolveSingleAssignedInitializer(
        IdentifierNameSyntax identifier,
        out ExpressionSyntax initializer)
    {
        initializer = null!;
        var targetName = identifier.Identifier.ValueText;
        if (string.IsNullOrWhiteSpace(targetName))
        {
            return false;
        }

        var enclosingCallable = identifier.Ancestors().FirstOrDefault(static n =>
            n is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or AccessorDeclarationSyntax);
        if (enclosingCallable is not null)
        {
            var matchingLocals = enclosingCallable.DescendantNodes()
                .OfType<LocalDeclarationStatementSyntax>()
                .SelectMany(static l => l.Declaration.Variables)
                .Where(v => string.Equals(v.Identifier.ValueText, targetName, StringComparison.Ordinal))
                .ToArray();

            if (matchingLocals.Length == 1 &&
                matchingLocals[0].Initializer?.Value is { } localInit &&
                localInit.Span.End < identifier.SpanStart)
            {
                var reassigned = enclosingCallable.DescendantNodes().Any(n =>
                    (n is AssignmentExpressionSyntax assign &&
                     assign.Left is IdentifierNameSyntax lhs &&
                     string.Equals(lhs.Identifier.ValueText, targetName, StringComparison.Ordinal)) ||
                    (n is ArgumentSyntax { RefKindKeyword.RawKind: not 0 } refArg &&
                     refArg.Expression is IdentifierNameSyntax refId &&
                     string.Equals(refId.Identifier.ValueText, targetName, StringComparison.Ordinal)));

                if (!reassigned)
                {
                    initializer = localInit;
                    return true;
                }
            }
        }

        var enclosingType = identifier.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
        if (enclosingType is not null)
        {
            var matchingConstOrReadonlyFields = enclosingType.Members
                .OfType<FieldDeclarationSyntax>()
                .Where(static f =>
                    f.Modifiers.Any(static m => m.IsKind(SyntaxKind.ConstKeyword)) ||
                    (f.Modifiers.Any(static m => m.IsKind(SyntaxKind.StaticKeyword)) &&
                     f.Modifiers.Any(static m => m.IsKind(SyntaxKind.ReadOnlyKeyword))))
                .SelectMany(static f => f.Declaration.Variables)
                .Where(v => string.Equals(v.Identifier.ValueText, targetName, StringComparison.Ordinal))
                .ToArray();

            if (matchingConstOrReadonlyFields.Length == 1 &&
                matchingConstOrReadonlyFields[0].Initializer?.Value is { } fieldInit)
            {
                initializer = fieldInit;
                return true;
            }
        }

        return false;
    }

    private static bool IsLegacyFallbackAfterSptRuntimeInCollection(ExpressionSyntax node)
    {
        // Exempt fallback legacy "SPT_Data" entries inside an array/collection initializer whose earlier
        // entry already probes SPT 5.0's "SPT_Runtime" + "SPT_Data" path (e.g. multi-version fallback arrays).
        SyntaxNode? current = node;
        while (current is not null)
        {
            if (current is StatementSyntax or BaseMethodDeclarationSyntax or AnonymousFunctionExpressionSyntax)
            {
                return false;
            }

            var parent = current.Parent;
            if (parent is InitializerExpressionSyntax init &&
                init.Kind() is SyntaxKind.ArrayInitializerExpression or SyntaxKind.CollectionInitializerExpression)
            {
                // Skip arrays passed directly as a single Path.Combine(new[] { ... }) segment list.
                if (IsPathCombineArrayArgument(init))
                {
                    current = init;
                    continue;
                }

                var exprIndex = init.Expressions.IndexOf((ExpressionSyntax)current);
                if (exprIndex > 0)
                {
                    for (var i = 0; i < exprIndex; i++)
                    {
                        if (ExpressionContainsSptRuntimeDataProbe(init.Expressions[i]))
                        {
                            return true;
                        }
                    }
                }
            }
            else if (parent is ExpressionElementSyntax exprElem &&
                     exprElem.Parent is CollectionExpressionSyntax coll)
            {
                if (coll.Parent is ArgumentSyntax collArg &&
                    collArg.Parent is ArgumentListSyntax { Arguments.Count: 1 } collArgList &&
                    collArgList.Parent is InvocationExpressionSyntax collInv &&
                    IsPathCombineOrJoinInvocation(collInv))
                {
                    current = coll;
                    continue;
                }

                var elemIndex = coll.Elements.IndexOf(exprElem);
                if (elemIndex > 0)
                {
                    for (var i = 0; i < elemIndex; i++)
                    {
                        if (coll.Elements[i] is ExpressionElementSyntax priorElem &&
                            ExpressionContainsSptRuntimeDataProbe(priorElem.Expression))
                        {
                            return true;
                        }
                    }
                }
            }

            current = parent;
        }

        return false;
    }

    private static bool IsPathCombineArrayArgument(InitializerExpressionSyntax init) =>
        init.Parent is ArrayCreationExpressionSyntax or ImplicitArrayCreationExpressionSyntax &&
        init.Parent.Parent is ArgumentSyntax arrArg &&
        arrArg.Parent is ArgumentListSyntax { Arguments.Count: 1 } arrArgList &&
        arrArgList.Parent is InvocationExpressionSyntax arrInv &&
        IsPathCombineOrJoinInvocation(arrInv);

    private static bool ExpressionContainsSptRuntimeDataProbe(ExpressionSyntax expression)
    {
        var hasSptRuntime = false;
        var hasSptData = false;

        foreach (var token in expression.DescendantTokens())
        {
            if (token.IsKind(SyntaxKind.StringLiteralToken) ||
                token.IsKind(SyntaxKind.Utf8StringLiteralToken) ||
                token.IsKind(SyntaxKind.SingleLineRawStringLiteralToken) ||
                token.IsKind(SyntaxKind.MultiLineRawStringLiteralToken) ||
                token.IsKind(SyntaxKind.Utf8SingleLineRawStringLiteralToken) ||
                token.IsKind(SyntaxKind.Utf8MultiLineRawStringLiteralToken) ||
                token.IsKind(SyntaxKind.InterpolatedStringTextToken))
            {
                var value = token.ValueText;
                if (value.Contains("SPT_Runtime", StringComparison.OrdinalIgnoreCase))
                {
                    hasSptRuntime = true;
                }

                if (value.Contains("SPT_Data", StringComparison.OrdinalIgnoreCase))
                {
                    hasSptData = true;
                }

                if (hasSptRuntime && hasSptData)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static ExpressionSyntax UnwrapParentheses(ExpressionSyntax expression)
    {
        var cur = expression;
        while (cur is ParenthesizedExpressionSyntax paren)
        {
            cur = paren.Expression;
        }
        return cur;
    }
}
