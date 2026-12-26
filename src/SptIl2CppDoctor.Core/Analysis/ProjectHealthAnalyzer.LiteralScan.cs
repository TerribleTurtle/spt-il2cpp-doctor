using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SptIl2CppDoctor.Analyzers;
using SptIl2CppDoctor.Core.Models;
using DoctorSeverity = SptIl2CppDoctor.Core.Models.DiagnosticSeverity;

namespace SptIl2CppDoctor.Core.Analysis;

public static partial class ProjectHealthAnalyzer
{
    [GeneratedRegex(@"(?:^|[^A-Za-z0-9_])(com\.(?:spt|aki)\.[A-Za-z0-9_.-]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LegacyGuidRegex();

    [GeneratedRegex(@"(?:^|[\\/""'\s])(SPT_Data|Aki_Data)(?:$|[\\/""'\s])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LegacyDataPathRegex();

    private static void ScanProjectXmlAndSourceLiterals(
        DiscoveredProject project,
        List<(string Path, XDocument Doc)> xmlChain,
        IReadOnlyList<string> csFiles,
        IReadOnlyCollection<string> preprocessorSymbols,
        List<DoctorDiagnostic> diagnostics)
    {
        var reportedGuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reportedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Scan XML element text and attribute values (XDocument automatically excludes XML <!-- comments -->)
        foreach (var (xmlPath, doc) in xmlChain)
        {
            foreach (var el in doc.Descendants())
            {
                foreach (var attr in el.Attributes())
                {
                    var (attrLine, attrCol) = GetXmlLocation(attr);
                    InspectLiteralText(
                        project.ProjectName,
                        xmlPath,
                        sourceType: el.Name.LocalName,
                        contextLabel: el.Name.LocalName,
                        attr.Value,
                        baseLine: attrLine,
                        baseColumn: attrCol,
                        charPositions: null,
                        astNode: null,
                        sptRuntimeHolePositions: null,
                        reportedGuids,
                        reportedPaths,
                        diagnostics);
                }

                if (!el.HasElements)
                {
                    var firstTextNode = el.Nodes().OfType<XText>().FirstOrDefault();
                    var (textLine, textCol) = GetXmlLocation((XObject?)firstTextNode ?? el);
                    InspectLiteralText(
                        project.ProjectName,
                        xmlPath,
                        sourceType: el.Name.LocalName,
                        contextLabel: el.Name.LocalName,
                        el.Value,
                        baseLine: textLine,
                        baseColumn: textCol,
                        charPositions: null,
                        astNode: null,
                        sptRuntimeHolePositions: null,
                        reportedGuids,
                        reportedPaths,
                        diagnostics);
                }
            }
        }

        // 2. Scan active C# string literals via Roslyn syntax tree (skipping inactive #if/#elif/#else regions, comments, and child-.csproj folders)
        CSharpParseOptions? parseOptions = null;
        foreach (var csFile in csFiles)
        {
            var source = File.ReadAllText(csFile);
            if (!MayContainLegacyLiteralCandidate(source))
            {
                continue;
            }

            parseOptions ??= new CSharpParseOptions(LanguageVersion.Preview, preprocessorSymbols: preprocessorSymbols);
            var tree = CSharpSyntaxTree.ParseText(source, parseOptions, path: csFile);
            var contextLabel = Path.GetFileName(csFile);

            foreach (var node in tree.GetRoot().DescendantNodes())
            {
                if (node is LiteralExpressionSyntax literalExpr &&
                    (literalExpr.IsKind(SyntaxKind.StringLiteralExpression) ||
                     literalExpr.IsKind(SyntaxKind.Utf8StringLiteralExpression)))
                {
                    var token = literalExpr.Token;
                    var literalText = token.ValueText;
                    if (string.IsNullOrWhiteSpace(literalText))
                    {
                        continue;
                    }

                    InspectCSharpTokenLiteral(
                        project.ProjectName,
                        csFile,
                        contextLabel,
                        tree,
                        literalExpr,
                        token,
                        literalText,
                        reportedGuids,
                        reportedPaths,
                        diagnostics);
                }
                else if (node is InterpolatedStringExpressionSyntax interpExpr)
                {
                    InspectCSharpInterpolatedString(
                        project.ProjectName,
                        csFile,
                        contextLabel,
                        tree,
                        interpExpr,
                        reportedGuids,
                        reportedPaths,
                        diagnostics);
                }
            }
        }
    }

    private static bool MayContainLegacyLiteralCandidate(string source) =>
        source.Contains("com.spt.", StringComparison.OrdinalIgnoreCase) ||
        source.Contains("com.aki.", StringComparison.OrdinalIgnoreCase) ||
        source.Contains("spt_data", StringComparison.OrdinalIgnoreCase) ||
        source.Contains("aki_data", StringComparison.OrdinalIgnoreCase) ||
        source.Contains("\\u", StringComparison.OrdinalIgnoreCase) ||
        source.Contains("\\x", StringComparison.OrdinalIgnoreCase);

    private static void InspectCSharpTokenLiteral(
        string projectName,
        string filePath,
        string contextLabel,
        SyntaxTree tree,
        LiteralExpressionSyntax literalExpr,
        SyntaxToken token,
        string text,
        HashSet<string> reportedGuids,
        HashSet<string> reportedPaths,
        List<DoctorDiagnostic> diagnostics)
    {
        foreach (Match gm in LegacyGuidRegex().Matches(text))
        {
            var guid = gm.Groups[1].Value;
            var (matchLine, matchCol) = ResolveStringTokenMatchProvenance(tree, token, text, gm.Groups[1].Index);
            EmitLegacyGuidDiagnostic(projectName, filePath, sourceType: null, contextLabel, guid, matchLine, matchCol, reportedGuids, diagnostics);
        }

        foreach (Match pm in LegacyDataPathRegex().Matches(text))
        {
            var legacyFolder = pm.Groups[1].Value;
            var matchIndex = pm.Groups[1].Index;
            if (IsGuardedSptRuntimeDataPath(legacyFolder, text, matchIndex, literalExpr, sptRuntimeHolePositions: null))
            {
                continue;
            }

            var (matchLine, matchCol) = ResolveStringTokenMatchProvenance(tree, token, text, matchIndex);
            EmitLegacyDataPathDiagnostic(projectName, filePath, sourceType: null, contextLabel, legacyFolder, matchLine, matchCol, reportedPaths, diagnostics);
        }
    }

    private static void InspectCSharpInterpolatedString(
        string projectName,
        string filePath,
        string contextLabel,
        SyntaxTree tree,
        InterpolatedStringExpressionSyntax interpExpr,
        HashSet<string> reportedGuids,
        HashSet<string> reportedPaths,
        List<DoctorDiagnostic> diagnostics)
    {
        var sb = new StringBuilder();
        var positions = new List<(int Line, int Column)>();
        HashSet<int>? sptRuntimeHolePositions = null;

        foreach (var part in interpExpr.Contents)
        {
            if (part is InterpolatedStringTextSyntax textPart)
            {
                var tok = textPart.TextToken;
                var val = tok.ValueText;
                for (var k = 0; k < val.Length; k++)
                {
                    sb.Append(val[k]);
                    positions.Add(ResolveStringTokenMatchProvenance(tree, tok, val, k));
                }
            }
            else if (part is InterpolationSyntax hole)
            {
                var holeSpan = tree.GetLineSpan(hole.Span);
                var holeIdx = sb.Length;
                if (ExpressionEndsWithSptRuntimeSegment(hole.Expression))
                {
                    sptRuntimeHolePositions ??= [];
                    sptRuntimeHolePositions.Add(holeIdx);
                }

                sb.Append(' ');
                positions.Add((holeSpan.StartLinePosition.Line + 1, holeSpan.StartLinePosition.Character + 1));
            }
        }

        if (sb.Length == 0)
        {
            return;
        }

        InspectLiteralText(
            projectName,
            filePath,
            sourceType: null,
            contextLabel,
            sb.ToString(),
            baseLine: null,
            baseColumn: null,
            charPositions: positions,
            astNode: interpExpr,
            sptRuntimeHolePositions,
            reportedGuids,
            reportedPaths,
            diagnostics);
    }

    private static void InspectLiteralText(
        string projectName,
        string filePath,
        string? sourceType,
        string contextLabel,
        string text,
        int? baseLine,
        int? baseColumn,
        IReadOnlyList<(int Line, int Column)>? charPositions,
        ExpressionSyntax? astNode,
        HashSet<int>? sptRuntimeHolePositions,
        HashSet<string> reportedGuids,
        HashSet<string> reportedPaths,
        List<DoctorDiagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        foreach (Match gm in LegacyGuidRegex().Matches(text))
        {
            var guid = gm.Groups[1].Value;
            var (matchLine, matchCol) = ResolveMatchProvenance(text, gm.Groups[1].Index, baseLine, baseColumn, charPositions);
            EmitLegacyGuidDiagnostic(projectName, filePath, sourceType, contextLabel, guid, matchLine, matchCol, reportedGuids, diagnostics);
        }

        foreach (Match pm in LegacyDataPathRegex().Matches(text))
        {
            var legacyFolder = pm.Groups[1].Value;
            var matchIndex = pm.Groups[1].Index;
            if (IsGuardedSptRuntimeDataPath(legacyFolder, text, matchIndex, astNode, sptRuntimeHolePositions))
            {
                continue;
            }

            var (matchLine, matchCol) = ResolveMatchProvenance(text, matchIndex, baseLine, baseColumn, charPositions);
            EmitLegacyDataPathDiagnostic(projectName, filePath, sourceType, contextLabel, legacyFolder, matchLine, matchCol, reportedPaths, diagnostics);
        }
    }

    private static void EmitLegacyGuidDiagnostic(
        string projectName,
        string filePath,
        string? sourceType,
        string contextLabel,
        string guid,
        int? matchLine,
        int? matchCol,
        HashSet<string> reportedGuids,
        List<DoctorDiagnostic> diagnostics)
    {
        if (!BepInDependencyAnalyzer.TryMapLegacySptGuid(guid, out var replacement))
        {
            return;
        }

        var lineKey = matchLine.HasValue ? $"line:{matchLine.Value}" : contextLabel;
        if (!reportedGuids.Add($"{filePath}|{lineKey}|{guid}"))
        {
            return;
        }

        var locationNote = matchLine.HasValue ? $"line {matchLine.Value}" : contextLabel;
        diagnostics.Add(new DoctorDiagnostic(
            RuleId: RuleIds.LegacySptGuid,
            Severity: DoctorSeverity.Warning,
            Certainty: DiagnosticCertainty.ConfirmedTrap,
            Message: $"Legacy plugin GUID literal '{guid}' found in '{Path.GetFileName(filePath)}' ({locationNote}); SPT 5.0 modules use 'com.sptushonka.*' GUIDs.",
            RecommendedFix: $"Update '{guid}' to '{replacement}' (and use SemVer range '>=' on versioned [BepInDependency] attributes).",
            AssemblyName: projectName,
            AssemblyPath: null,
            SourceType: sourceType,
            SourceMember: null,
            TargetAssembly: null,
            TargetType: null,
            TargetMember: guid,
            FilePath: filePath,
            Line: matchLine,
            Column: matchCol));
    }

    private static void EmitLegacyDataPathDiagnostic(
        string projectName,
        string filePath,
        string? sourceType,
        string contextLabel,
        string legacyFolder,
        int? matchLine,
        int? matchCol,
        HashSet<string> reportedPaths,
        List<DoctorDiagnostic> diagnostics)
    {
        var lineKey = matchLine.HasValue ? $"line:{matchLine.Value}" : contextLabel;
        if (!reportedPaths.Add($"{filePath}|{lineKey}|{legacyFolder}"))
        {
            return;
        }

        var locationNote = matchLine.HasValue ? $"line {matchLine.Value}" : contextLabel;
        diagnostics.Add(new DoctorDiagnostic(
            RuleId: RuleIds.LegacySptDataPath,
            Severity: DoctorSeverity.Warning,
            Certainty: DiagnosticCertainty.ConfirmedTrap,
            Message: $"Legacy runtime path literal '{legacyFolder}' found in '{Path.GetFileName(filePath)}' ({locationNote}); SPT 5.0 moved root-level 'SPT_Data' under 'SPT_Runtime' (e.g. 'SPT_Runtime/SPT_Data' or 'SPT_Runtime/user').",
            RecommendedFix: $"Update root-level '{legacyFolder}' to live under 'SPT_Runtime' (e.g. Path.Combine(root, \"SPT_Runtime\", \"SPT_Data\", ...)), or use RequestHandler HTTP endpoints instead of disk paths.",
            AssemblyName: projectName,
            AssemblyPath: null,
            SourceType: sourceType,
            SourceMember: null,
            TargetAssembly: null,
            TargetType: null,
            TargetMember: legacyFolder,
            FilePath: filePath,
            Line: matchLine,
            Column: matchCol));
    }

    private static (int Line, int Column) ResolveStringTokenMatchProvenance(
        SyntaxTree tree,
        SyntaxToken token,
        string valueText,
        int matchIndex)
    {
        var lineSpan = tree.GetLineSpan(token.Span);
        var tokenStartLine = lineSpan.StartLinePosition.Line + 1;
        var tokenStartCol = lineSpan.StartLinePosition.Character + 1;

        var newlines = 0;
        var lastNewlineIdx = -1;
        var limit = Math.Min(Math.Max(0, matchIndex), valueText.Length);
        for (var k = 0; k < limit; k++)
        {
            if (valueText[k] == '\n')
            {
                newlines++;
                lastNewlineIdx = k;
            }
        }

        if (token.IsKind(SyntaxKind.MultiLineRawStringLiteralToken) ||
            token.IsKind(SyntaxKind.Utf8MultiLineRawStringLiteralToken))
        {
            var line = tokenStartLine + 1 + newlines;
            var closingLineText = tree.GetText().Lines[lineSpan.EndLinePosition.Line].ToString();
            var closingIndent = 0;
            while (closingIndent < closingLineText.Length && char.IsWhiteSpace(closingLineText[closingIndent]))
            {
                closingIndent++;
            }

            var offsetInLine = newlines > 0 ? limit - lastNewlineIdx - 1 : limit;
            return (line, Math.Max(1, closingIndent + 1 + offsetInLine));
        }

        if (newlines > 0)
        {
            return (tokenStartLine + newlines, Math.Max(1, limit - lastNewlineIdx));
        }

        var prefixLen = 0;
        if (!token.IsKind(SyntaxKind.InterpolatedStringTextToken))
        {
            var raw = token.Text;
            if (token.IsKind(SyntaxKind.SingleLineRawStringLiteralToken) ||
                token.IsKind(SyntaxKind.Utf8SingleLineRawStringLiteralToken))
            {
                while (prefixLen < raw.Length && raw[prefixLen] == '"')
                {
                    prefixLen++;
                }
            }
            else if (raw.StartsWith("@\"", StringComparison.Ordinal))
            {
                prefixLen = 2;
            }
            else if (raw.StartsWith('"'))
            {
                prefixLen = 1;
            }
        }

        return (tokenStartLine, Math.Max(1, tokenStartCol + prefixLen + limit));
    }

    private static (int? Line, int? Column) ResolveMatchProvenance(
        string text,
        int matchIndex,
        int? baseLine,
        int? baseColumn,
        IReadOnlyList<(int Line, int Column)>? charPositions)
    {
        if (charPositions is not null && matchIndex >= 0 && matchIndex < charPositions.Count)
        {
            var pos = charPositions[matchIndex];
            return (pos.Line, pos.Column);
        }

        if (!baseLine.HasValue)
        {
            return (null, null);
        }

        var newlines = 0;
        var lastNewlineIdx = -1;
        var limit = Math.Min(matchIndex, text.Length);
        for (var k = 0; k < limit; k++)
        {
            if (text[k] == '\n')
            {
                newlines++;
                lastNewlineIdx = k;
            }
        }

        var line = baseLine.Value + newlines;
        int? col = newlines > 0
            ? matchIndex - lastNewlineIdx
            : baseColumn;
        return (line, col);
    }
}
