using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using SptIl2CppDoctor.Core.Metadata;

namespace SptIl2CppDoctor.Core.Analysis;

public static partial class ProjectHealthAnalyzer
{
    private static readonly EnumerationOptions TopDirectoryCaseInsensitive = new()
    {
        MatchCasing = MatchCasing.CaseInsensitive,
        RecurseSubdirectories = false,
        AttributesToSkip = FileAttributes.None,
        IgnoreInaccessible = false,
    };

    internal static void AppendUnconditionalDefineConstants(
        string rawDefineValue,
        Dictionary<string, string> msbuildProps,
        List<string> unconditionalDefines)
    {
        var currentJoined = string.Join(";", unconditionalDefines);
        var withSelfExpanded = rawDefineValue.Replace("$(DefineConstants)", currentJoined, StringComparison.OrdinalIgnoreCase);
        var expanded = ExpandSimpleProperties(withSelfExpanded, msbuildProps);
        foreach (var sym in expanded.Split([';', ',', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (SyntaxFacts.IsValidIdentifier(sym) &&
                !unconditionalDefines.Contains(sym, StringComparer.Ordinal))
            {
                unconditionalDefines.Add(sym);
            }
        }
    }

    internal static HashSet<string> BuildEffectivePreprocessorSymbols(
        IEnumerable<string> unconditionalDefines,
        IReadOnlyList<string> tfms)
    {
        var symbols = new HashSet<string>(unconditionalDefines, StringComparer.Ordinal);
        if (tfms.Count > 0 && tfms.All(IsModernCoreClrTargetFramework))
        {
            var highestMajor = 0;
            foreach (var tfm in tfms)
            {
                if (TryParseModernCoreClrMajorVersion(tfm, out var major) && major > highestMajor)
                {
                    highestMajor = major;
                }
            }

            if (highestMajor >= 6)
            {
                symbols.Add("NET");
                symbols.Add("NETCOREAPP");
                symbols.Add("NET5_0_OR_GREATER");
                for (var v = 6; v <= highestMajor; v++)
                {
                    symbols.Add($"NET{v}_0_OR_GREATER");
                }

                symbols.Add($"NET{highestMajor}_0");
            }
        }
        else if (tfms.Count > 0 && tfms.All(static t => t.Equals("netstandard2.1", StringComparison.OrdinalIgnoreCase)))
        {
            symbols.Add("NETSTANDARD");
            symbols.Add("NETSTANDARD2_0_OR_GREATER");
            symbols.Add("NETSTANDARD2_1_OR_GREATER");
            symbols.Add("NETSTANDARD2_1");
        }

        return symbols;
    }

    internal static bool HasMsBuildCondition(XElement element)
    {
        for (var cur = element; cur is not null; cur = cur.Parent)
        {
            if (GetAttributeOrdinalIgnoreCase(cur, "Condition") is not null)
            {
                return true;
            }
        }

        return false;
    }

    internal static bool IsEmptyDefaultPropertyCondition(XElement element, string propertyName)
    {
        var lhsPattern = $"'$({propertyName})'==''";
        var rhsPattern = $"''=='$({propertyName})'";

        for (var cur = element; cur is not null; cur = cur.Parent)
        {
            var rawCondition = GetAttributeOrdinalIgnoreCase(cur, "Condition");
            if (string.IsNullOrWhiteSpace(rawCondition))
            {
                continue;
            }

            var compact = string.Concat(rawCondition.Where(static c => !char.IsWhiteSpace(c)));
            if (compact.Equals(lhsPattern, StringComparison.OrdinalIgnoreCase) ||
                compact.Equals(rhsPattern, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    internal enum MsBuildConditionResult
    {
        Unknown = 0,
        True = 1,
        False = 2,
    }

    internal sealed record ActiveBranchContext(
        Dictionary<string, string> Properties,
        Dictionary<string, string> ConditionEvalProperties,
        bool HasNet10Branch);

    internal static ActiveBranchContext BuildActiveBranchContext(List<(string Path, XDocument Doc)> xmlChain)
    {
        var preliminaryProps = CollectSimpleMsBuildProperties(xmlChain);
        var evalProps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        string? firstNet10Tfm = null;
        XElement? firstNet10Element = null;
        var hasCompetingNonNet10ConditionWithConfig = false;

        foreach (var (_, doc) in xmlChain)
        {
            foreach (var el in doc.Descendants())
            {
                if (IsInsideMsBuildTarget(el))
                {
                    continue;
                }

                var local = el.Name.LocalName;
                if (!local.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase) &&
                    !local.Equals("TargetFrameworks", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var expanded = ExpandSimpleProperties(el.Value, preliminaryProps);
                var pieces = expanded.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var resolvedPieces = pieces.Where(static p => !p.Contains("$(", StringComparison.Ordinal)).ToArray();
                var net10Piece = resolvedPieces.FirstOrDefault(IsNet10TargetFramework);
                var isUnconditional = !HasMsBuildCondition(el);
                if (net10Piece is not null)
                {
                    if (firstNet10Tfm is null || isUnconditional)
                    {
                        firstNet10Tfm = net10Piece;
                        firstNet10Element = el;
                    }
                }
                else if (resolvedPieces.Length > 0)
                {
                    if (isUnconditional)
                    {
                        // A later unconditional <TargetFramework>/<TargetFrameworks> (e.g. in .csproj)
                        // overrides an earlier Directory.Build.props net10.0 default.
                        firstNet10Tfm = null;
                        firstNet10Element = null;
                    }

                    for (var cur = el; cur is not null; cur = cur.Parent)
                    {
                        var cond = GetAttributeOrdinalIgnoreCase(cur, "Condition");
                        if (!string.IsNullOrWhiteSpace(cond) &&
                            cond.Contains("$(Configuration)", StringComparison.OrdinalIgnoreCase))
                        {
                            hasCompetingNonNet10ConditionWithConfig = true;
                        }
                    }
                }
            }
        }

        var hasNet10Branch = firstNet10Tfm is not null;
        if (hasNet10Branch)
        {
            evalProps["TargetFramework"] = firstNet10Tfm!;
            if (firstNet10Element is not null)
            {
                SeedConditionPropertiesFromWinningBranch(firstNet10Element, evalProps);
            }

            if (hasCompetingNonNet10ConditionWithConfig && !evalProps.ContainsKey("Configuration"))
            {
                evalProps["Configuration"] = "Release";
            }
        }

        // Re-collect properties skipping inactive conditional branches (where Condition evaluates to False).
        var activeProps = CollectSimpleMsBuildProperties(xmlChain, evalProps);
        foreach (var (k, v) in activeProps)
        {
            evalProps.TryAdd(k, v);
        }

        return new ActiveBranchContext(activeProps, evalProps, hasNet10Branch);
    }

    private static void SeedConditionPropertiesFromWinningBranch(
        XElement element,
        Dictionary<string, string> evalProps)
    {
        for (var cur = element; cur is not null; cur = cur.Parent)
        {
            var rawCond = GetAttributeOrdinalIgnoreCase(cur, "Condition");
            if (string.IsNullOrWhiteSpace(rawCond))
            {
                continue;
            }

            foreach (var clause in SplitConditionByLogicalOperator(rawCond, "And"))
            {
                var trimmed = StripOuterParens(clause.Trim());
                if (trimmed.Contains(" Or ", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var eqIdx = trimmed.IndexOf("==", StringComparison.Ordinal);
                if (eqIdx > 0)
                {
                    var lhs = UnquoteMsBuildToken(trimmed[..eqIdx].Trim());
                    var rhs = UnquoteMsBuildToken(trimmed[(eqIdx + 2)..].Trim());
                    if (TryExtractSimplePropertyName(lhs, out var propName) && !rhs.Contains("$(", StringComparison.Ordinal))
                    {
                        if (!propName.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(rhs))
                        {
                            evalProps[propName] = rhs;
                        }
                    }
                    else if (TryExtractSimplePropertyName(rhs, out propName) && !lhs.Contains("$(", StringComparison.Ordinal))
                    {
                        if (!propName.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(lhs))
                        {
                            evalProps[propName] = lhs;
                        }
                    }

                    continue;
                }

                var neqIdx = trimmed.IndexOf("!=", StringComparison.Ordinal);
                if (neqIdx > 0)
                {
                    var lhs = UnquoteMsBuildToken(trimmed[..neqIdx].Trim());
                    var rhs = UnquoteMsBuildToken(trimmed[(neqIdx + 2)..].Trim());
                    if (TryExtractSimplePropertyName(lhs, out var propName) && rhs.Length == 0)
                    {
                        evalProps.TryAdd(propName, "true");
                    }
                    else if (TryExtractSimplePropertyName(rhs, out propName) && lhs.Length == 0)
                    {
                        evalProps.TryAdd(propName, "true");
                    }
                }
            }
        }
    }

    internal static MsBuildConditionResult EvaluateElementConditionChain(
        XElement element,
        Dictionary<string, string> evalProps,
        bool excludeTargetFrameworkProperty = false)
    {
        var overall = MsBuildConditionResult.True;

        for (var cur = element; cur is not null; cur = cur.Parent)
        {
            var rawCond = GetAttributeOrdinalIgnoreCase(cur, "Condition");
            if (string.IsNullOrWhiteSpace(rawCond))
            {
                continue;
            }

            var res = EvaluateMsBuildCondition(rawCond, evalProps, excludeTargetFrameworkProperty);
            if (res == MsBuildConditionResult.False)
            {
                return MsBuildConditionResult.False;
            }

            if (res == MsBuildConditionResult.Unknown)
            {
                overall = MsBuildConditionResult.Unknown;
            }
        }

        return overall;
    }

    private static MsBuildConditionResult EvaluateMsBuildCondition(
        string rawCondition,
        Dictionary<string, string> evalProps,
        bool excludeTargetFrameworkProperty)
    {
        var expr = StripOuterParens(rawCondition.Trim());
        if (expr.Length == 0)
        {
            return MsBuildConditionResult.True;
        }

        var orParts = SplitConditionByLogicalOperator(expr, "Or");
        if (orParts.Count > 1)
        {
            var hasUnknown = false;
            foreach (var part in orParts)
            {
                var r = EvaluateMsBuildCondition(part, evalProps, excludeTargetFrameworkProperty);
                if (r == MsBuildConditionResult.True)
                {
                    return MsBuildConditionResult.True;
                }

                if (r == MsBuildConditionResult.Unknown)
                {
                    hasUnknown = true;
                }
            }

            return hasUnknown ? MsBuildConditionResult.Unknown : MsBuildConditionResult.False;
        }

        var andParts = SplitConditionByLogicalOperator(expr, "And");
        if (andParts.Count > 1)
        {
            var hasUnknown = false;
            foreach (var part in andParts)
            {
                var r = EvaluateMsBuildCondition(part, evalProps, excludeTargetFrameworkProperty);
                if (r == MsBuildConditionResult.False)
                {
                    return MsBuildConditionResult.False;
                }

                if (r == MsBuildConditionResult.Unknown)
                {
                    hasUnknown = true;
                }
            }

            return hasUnknown ? MsBuildConditionResult.Unknown : MsBuildConditionResult.True;
        }

        if (expr.StartsWith('!') && !expr.StartsWith("!=", StringComparison.Ordinal))
        {
            var inner = EvaluateMsBuildCondition(expr[1..], evalProps, excludeTargetFrameworkProperty);
            return inner switch
            {
                MsBuildConditionResult.True => MsBuildConditionResult.False,
                MsBuildConditionResult.False => MsBuildConditionResult.True,
                _ => MsBuildConditionResult.Unknown,
            };
        }

        // Handle == and != comparisons outside quotes/parens
        if (TrySplitTopLevelComparison(expr, out var op, out var rawLhs, out var rawRhs))
        {
            var lhs = EvaluateConditionAtom(rawLhs, evalProps, excludeTargetFrameworkProperty);
            var rhs = EvaluateConditionAtom(rawRhs, evalProps, excludeTargetFrameworkProperty);
            if (lhs is null || rhs is null)
            {
                return MsBuildConditionResult.Unknown;
            }

            var equal = string.Equals(lhs, rhs, StringComparison.OrdinalIgnoreCase);
            return op == "=="
                ? (equal ? MsBuildConditionResult.True : MsBuildConditionResult.False)
                : (!equal ? MsBuildConditionResult.True : MsBuildConditionResult.False);
        }

        // Handle property string methods or standalone booleans (e.g. $(TargetFramework.StartsWith('net10')) or $(SPT5))
        var atom = EvaluateConditionAtom(expr, evalProps, excludeTargetFrameworkProperty);
        if (atom is not null)
        {
            if (atom.Equals("true", StringComparison.OrdinalIgnoreCase))
            {
                return MsBuildConditionResult.True;
            }

            if (atom.Equals("false", StringComparison.OrdinalIgnoreCase))
            {
                return MsBuildConditionResult.False;
            }
        }

        return MsBuildConditionResult.Unknown;
    }

    private static string? EvaluateConditionAtom(
        string rawToken,
        Dictionary<string, string> evalProps,
        bool excludeTargetFrameworkProperty)
    {
        var unquoted = UnquoteMsBuildToken(rawToken.Trim());

        // Support $(Prop.StartsWith('x')) / $(Prop.Contains('x')) / $(Prop.EndsWith('x'))
        if (unquoted.StartsWith("$(", StringComparison.Ordinal) && unquoted.EndsWith(')') &&
            TryEvaluatePropertyStringMethod(unquoted, evalProps, excludeTargetFrameworkProperty, out var methodBool))
        {
            return methodBool ? "true" : "false";
        }

        var expanded = ExpandConditionProperties(unquoted, evalProps, excludeTargetFrameworkProperty);
        return expanded.Contains("$(", StringComparison.Ordinal) || expanded.Contains("@(", StringComparison.Ordinal)
            ? null
            : expanded;
    }

    private static bool TryEvaluatePropertyStringMethod(
        string expr,
        Dictionary<string, string> evalProps,
        bool excludeTargetFrameworkProperty,
        out bool result)
    {
        result = false;
        var inner = expr[2..^1].Trim();
        var dotIdx = inner.IndexOf('.', StringComparison.Ordinal);
        var openParen = inner.IndexOf('(', StringComparison.Ordinal);
        if (dotIdx <= 0 || openParen <= dotIdx + 1 || !inner.EndsWith(')'))
        {
            return false;
        }

        var propName = inner[..dotIdx].Trim();
        if (excludeTargetFrameworkProperty && propName.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!evalProps.TryGetValue(propName, out var propVal))
        {
            return false;
        }

        var methodName = inner[(dotIdx + 1)..openParen].Trim();
        var argsRaw = inner[(openParen + 1)..^1].Trim();
        var args = SplitMsBuildCallArguments(argsRaw);
        if (args.Count is < 1 or > 2)
        {
            return false;
        }

        var comparison = StringComparison.OrdinalIgnoreCase;
        if (args.Count == 2)
        {
            var cmpToken = UnquoteMsBuildStringLiteral(args[1].Trim());
            if (!TryParseMsBuildStringComparison(cmpToken, out comparison))
            {
                return false;
            }
        }

        var arg = UnquoteMsBuildStringLiteral(args[0].Trim());
        if (arg.Contains("$(", StringComparison.Ordinal))
        {
            return false;
        }

        if (methodName.Equals("StartsWith", StringComparison.OrdinalIgnoreCase))
        {
            result = propVal.StartsWith(arg, comparison);
            return true;
        }

        if (methodName.Equals("EndsWith", StringComparison.OrdinalIgnoreCase))
        {
            result = propVal.EndsWith(arg, comparison);
            return true;
        }

        if (methodName.Equals("Contains", StringComparison.OrdinalIgnoreCase))
        {
            result = propVal.Contains(arg, comparison);
            return true;
        }

        return false;
    }

    private static List<string> SplitMsBuildCallArguments(string raw)
    {
        var args = new List<string>();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return args;
        }

        var quoteChar = '\0';
        var start = 0;
        for (var i = 0; i < raw.Length; i++)
        {
            var c = raw[i];
            if (quoteChar != '\0')
            {
                if (c == quoteChar)
                {
                    quoteChar = '\0';
                }
            }
            else if (c is '\'' or '"' or '`')
            {
                quoteChar = c;
            }
            else if (c == ',')
            {
                args.Add(raw[start..i]);
                start = i + 1;
            }
        }

        args.Add(raw[start..]);
        return args;
    }

    private static string UnquoteMsBuildStringLiteral(string token)
    {
        if (token.Length >= 2 &&
            ((token[0] == '\'' && token[^1] == '\'') ||
             (token[0] == '"' && token[^1] == '"') ||
             (token[0] == '`' && token[^1] == '`')))
        {
            return token[1..^1];
        }

        return token;
    }

    private static bool TryParseMsBuildStringComparison(string token, out StringComparison comparison)
    {
        var trimmed = token.Trim();
        var lastDot = trimmed.LastIndexOf('.');
        var name = lastDot >= 0 ? trimmed[(lastDot + 1)..] : trimmed;
        if (name.Length > 0 &&
            char.IsLetter(name[0]) &&
            Enum.TryParse<StringComparison>(name, ignoreCase: true, out comparison) &&
            Enum.IsDefined(comparison))
        {
            return true;
        }

        comparison = StringComparison.OrdinalIgnoreCase;
        return false;
    }

    private static string ExpandConditionProperties(
        string rawValue,
        Dictionary<string, string> evalProps,
        bool excludeTargetFrameworkProperty)
    {
        if (string.IsNullOrEmpty(rawValue) || !rawValue.Contains("$(", StringComparison.Ordinal))
        {
            return rawValue;
        }

        var result = rawValue;
        for (var pass = 0; pass < 3 && result.Contains("$(", StringComparison.Ordinal); pass++)
        {
            var changed = false;
            foreach (var (k, v) in evalProps)
            {
                if (excludeTargetFrameworkProperty && k.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var token = $"$({k})";
                if (result.Contains(token, StringComparison.OrdinalIgnoreCase))
                {
                    result = result.Replace(token, v, StringComparison.OrdinalIgnoreCase);
                    changed = true;
                }
            }

            if (!changed)
            {
                break;
            }
        }

        return result;
    }

    private static List<string> SplitConditionByLogicalOperator(string expr, string logicalOp)
    {
        var parts = new List<string>();
        var depth = 0;
        var inSingleQuote = false;
        var start = 0;

        for (var i = 0; i < expr.Length; i++)
        {
            var ch = expr[i];
            if (ch == '\'')
            {
                inSingleQuote = !inSingleQuote;
                continue;
            }

            if (inSingleQuote)
            {
                continue;
            }

            if (ch == '(')
            {
                depth++;
                continue;
            }

            if (ch == ')')
            {
                if (depth > 0)
                {
                    depth--;
                }
                continue;
            }

            if (depth == 0 &&
                i > 0 &&
                i + logicalOp.Length < expr.Length &&
                IsLogicalOpBoundary(expr[i - 1]) &&
                IsLogicalOpBoundary(expr[i + logicalOp.Length]) &&
                expr.AsSpan(i, logicalOp.Length).Equals(logicalOp, StringComparison.OrdinalIgnoreCase))
            {
                parts.Add(expr[start..i].Trim());
                i += logicalOp.Length - 1;
                start = i + 1;
            }
        }

        parts.Add(expr[start..].Trim());
        return parts;
    }

    private static bool IsLogicalOpBoundary(char ch) =>
        char.IsWhiteSpace(ch) || ch is '(' or ')';

    private static bool TrySplitTopLevelComparison(string expr, out string op, out string lhs, out string rhs)
    {
        op = string.Empty;
        lhs = string.Empty;
        rhs = string.Empty;
        var depth = 0;
        var inSingleQuote = false;

        for (var i = 0; i < expr.Length - 1; i++)
        {
            var ch = expr[i];
            if (ch == '\'')
            {
                inSingleQuote = !inSingleQuote;
                continue;
            }

            if (inSingleQuote)
            {
                continue;
            }

            if (ch == '(')
            {
                depth++;
                continue;
            }

            if (ch == ')')
            {
                if (depth > 0)
                {
                    depth--;
                }
                continue;
            }

            if (depth == 0)
            {
                if (ch == '=' && expr[i + 1] == '=')
                {
                    op = "==";
                    lhs = expr[..i];
                    rhs = expr[(i + 2)..];
                    return true;
                }

                if (ch == '!' && expr[i + 1] == '=')
                {
                    op = "!=";
                    lhs = expr[..i];
                    rhs = expr[(i + 2)..];
                    return true;
                }
            }
        }

        return false;
    }

    private static string StripOuterParens(string expr)
    {
        while (expr.Length >= 2 && expr[0] == '(' && expr[^1] == ')')
        {
            var depth = 0;
            var inSingleQuote = false;
            var wrapsWhole = true;
            for (var i = 0; i < expr.Length - 1; i++)
            {
                var ch = expr[i];
                if (ch == '\'')
                {
                    inSingleQuote = !inSingleQuote;
                    continue;
                }

                if (inSingleQuote)
                {
                    continue;
                }

                if (ch == '(')
                {
                    depth++;
                }
                else if (ch == ')')
                {
                    depth--;
                    if (depth == 0)
                    {
                        wrapsWhole = false;
                        break;
                    }
                }
            }

            if (!wrapsWhole)
            {
                break;
            }

            expr = expr[1..^1].Trim();
        }

        return expr;
    }

    private static string UnquoteMsBuildToken(string token) =>
        token.Length >= 2 && token[0] == '\'' && token[^1] == '\''
            ? token[1..^1]
            : token;

    private static bool TryExtractSimplePropertyName(string token, out string propName)
    {
        propName = string.Empty;
        if (!token.StartsWith("$(", StringComparison.Ordinal) || !token.EndsWith(')') || token.Length <= 3)
        {
            return false;
        }

        var inner = token[2..^1].Trim();
        if (inner.Length == 0 || inner.IndexOfAny(['$', '(', ')', '.', ' ']) >= 0)
        {
            return false;
        }

        propName = inner;
        return true;
    }

    internal static Dictionary<string, string> CollectSimpleMsBuildProperties(
        List<(string Path, XDocument Doc)> xmlChain,
        Dictionary<string, string>? conditionEvalProps = null)
    {
        var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var explicitProps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var csprojPath = xmlChain
            .FirstOrDefault(static x => x.Path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            .Path;
        if (!string.IsNullOrWhiteSpace(csprojPath))
        {
            var projName = Path.GetFileNameWithoutExtension(csprojPath);
            if (!string.IsNullOrEmpty(projName))
            {
                props["MSBuildProjectName"] = projName;
                props["ProjectName"] = projName;
                props["MSBuildProjectFile"] = Path.GetFileName(csprojPath);
                props["MSBuildProjectExtension"] = Path.GetExtension(csprojPath);
                props["RootNamespace"] = projName;
            }
        }

        foreach (var (_, doc) in xmlChain)
        {
            foreach (var pg in doc.Descendants().Where(static e =>
                         e.Name.LocalName.Equals("PropertyGroup", StringComparison.OrdinalIgnoreCase) &&
                         !IsInsideMsBuildTarget(e)))
            {
                var pgDefinesTfm = pg.Elements().Any(static e =>
                    e.Name.LocalName.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase) ||
                    e.Name.LocalName.Equals("TargetFrameworks", StringComparison.OrdinalIgnoreCase));
                if (conditionEvalProps is not null &&
                    EvaluateElementConditionChain(pg, conditionEvalProps, excludeTargetFrameworkProperty: pgDefinesTfm) == MsBuildConditionResult.False)
                {
                    continue;
                }

                foreach (var prop in pg.Elements())
                {
                    if (!prop.HasElements)
                    {
                        var propName = prop.Name.LocalName;
                        if (explicitProps.Contains(propName) && IsEmptyDefaultPropertyCondition(prop, propName))
                        {
                            continue;
                        }

                        var isTfmProp = propName.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase) ||
                                        propName.Equals("TargetFrameworks", StringComparison.OrdinalIgnoreCase);
                        if (conditionEvalProps is not null &&
                            EvaluateElementConditionChain(prop, conditionEvalProps, excludeTargetFrameworkProperty: isTfmProp) == MsBuildConditionResult.False)
                        {
                            continue;
                        }

                        var val = ExpandSimpleProperties(prop.Value.Trim(), props);
                        if (!string.IsNullOrEmpty(val))
                        {
                            props[propName] = val;
                            explicitProps.Add(propName);
                        }
                    }
                }
            }
        }

        for (var pass = 0; pass < 2; pass++)
        {
            var anyChanged = false;
            foreach (var key in props.Keys.ToArray())
            {
                var current = props[key];
                if (!current.Contains("$(", StringComparison.Ordinal) ||
                    current.Contains($"$({key})", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var expanded = ExpandSimpleProperties(current, props);
                if (!string.Equals(expanded, current, StringComparison.Ordinal))
                {
                    props[key] = expanded;
                    anyChanged = true;
                }
            }

            if (!anyChanged)
            {
                break;
            }
        }

        return props;
    }

    internal static Dictionary<string, List<string>> CollectSimpleMsBuildItems(
        List<(string Path, XDocument Doc)> xmlChain,
        Dictionary<string, string> msbuildProps,
        Dictionary<string, string>? conditionEvalProps = null)
    {
        var items = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, doc) in xmlChain)
        {
            foreach (var ig in doc.Descendants().Where(static e =>
                         e.Name.LocalName.Equals("ItemGroup", StringComparison.OrdinalIgnoreCase) &&
                         !IsInsideMsBuildTarget(e)))
            {
                if (conditionEvalProps is not null &&
                    EvaluateElementConditionChain(ig, conditionEvalProps) == MsBuildConditionResult.False)
                {
                    continue;
                }

                foreach (var el in ig.Elements())
                {
                    if (conditionEvalProps is not null &&
                        EvaluateElementConditionChain(el, conditionEvalProps) == MsBuildConditionResult.False)
                    {
                        continue;
                    }

                    var itemType = el.Name.LocalName;
                    if (itemType.Equals("Compile", StringComparison.OrdinalIgnoreCase) ||
                        itemType.Equals("None", StringComparison.OrdinalIgnoreCase) ||
                        itemType.Equals("Content", StringComparison.OrdinalIgnoreCase) ||
                        itemType.Equals("EmbeddedResource", StringComparison.OrdinalIgnoreCase) ||
                        itemType.Equals("PackageReference", StringComparison.OrdinalIgnoreCase) ||
                        itemType.Equals("Reference", StringComparison.OrdinalIgnoreCase) ||
                        itemType.Equals("ProjectReference", StringComparison.OrdinalIgnoreCase) ||
                        itemType.Equals("AssemblyAttribute", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var rawInc = GetAttributeOrdinalIgnoreCase(el, "Include");
                    if (string.IsNullOrWhiteSpace(rawInc))
                    {
                        continue;
                    }

                    var expanded = ExpandSimpleProperties(rawInc, msbuildProps);
                    if (!items.TryGetValue(itemType, out var list))
                    {
                        list = [];
                        items[itemType] = list;
                    }

                    foreach (var piece in expanded.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (!piece.Contains("$(", StringComparison.Ordinal) &&
                            !piece.Contains("@(", StringComparison.Ordinal))
                        {
                            list.Add(piece);
                        }
                    }
                }
            }
        }

        return items;
    }

    internal static IEnumerable<string> ExpandReferenceIncludeNames(
        string? rawInclude,
        Dictionary<string, List<string>> customItems,
        Dictionary<string, string> msbuildProps)
    {
        if (string.IsNullOrWhiteSpace(rawInclude))
        {
            yield break;
        }

        var expanded = ExpandSimpleProperties(rawInclude, msbuildProps);
        foreach (var token in expanded.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (token.StartsWith("@(", StringComparison.Ordinal) &&
                token.EndsWith(')') &&
                token.Length > 3)
            {
                var itemName = token[2..^1].Trim();
                if (customItems.TryGetValue(itemName, out var itemValues))
                {
                    foreach (var itemVal in itemValues)
                    {
                        if (TryExtractReferenceShortAssemblyName(itemVal, out var norm))
                        {
                            yield return norm;
                        }
                    }
                }
                continue;
            }

            if (TryExtractReferenceShortAssemblyName(token, out var singleNorm))
            {
                yield return singleNorm;
            }
        }
    }

    internal static bool TryExtractReferenceShortAssemblyName(string rawToken, out string shortAssemblyName)
    {
        shortAssemblyName = string.Empty;
        if (string.IsNullOrWhiteSpace(rawToken))
        {
            return false;
        }

        var trimmed = rawToken.Trim();
        var lastSep = trimmed.LastIndexOfAny(['\\', '/']);
        var leaf = lastSep >= 0 ? trimmed[(lastSep + 1)..] : trimmed;
        if (string.IsNullOrWhiteSpace(leaf) ||
            leaf.Contains("$(", StringComparison.Ordinal) ||
            leaf.Contains("@(", StringComparison.Ordinal) ||
            leaf.Contains("%(", StringComparison.Ordinal))
        {
            return false;
        }

        var norm = MethodAddressDb.NormalizeShortAssemblyName(leaf);
        if (string.IsNullOrWhiteSpace(norm))
        {
            return false;
        }

        shortAssemblyName = norm;
        return true;
    }

    internal static bool ContainsLegacyMonoManagedPath(string? expandedPath) =>
        !string.IsNullOrWhiteSpace(expandedPath) &&
        (expandedPath.Contains(@"EscapeFromTarkov_Data\Managed", StringComparison.OrdinalIgnoreCase) ||
         expandedPath.Contains("EscapeFromTarkov_Data/Managed", StringComparison.OrdinalIgnoreCase));

    internal static bool IsInsideMsBuildTarget(XElement element)
    {
        for (var p = element.Parent; p is not null; p = p.Parent)
        {
            if (p.Name.LocalName.Equals("Target", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    internal static bool IsIl2CppStubProjectReferenceName(string refProjectName) =>
        refProjectName.Equals("BepInEx.Unity.IL2CPP", StringComparison.OrdinalIgnoreCase) ||
        refProjectName.StartsWith("BepInExUnityIl2Cpp", StringComparison.OrdinalIgnoreCase);

    internal static string ExpandSimpleProperties(string rawValue, Dictionary<string, string> properties)
    {
        if (string.IsNullOrEmpty(rawValue) || !rawValue.Contains("$(", StringComparison.Ordinal))
        {
            return rawValue;
        }

        var result = rawValue;
        for (var pass = 0; pass < 3 && result.Contains("$(", StringComparison.Ordinal); pass++)
        {
            var changed = false;
            foreach (var (k, v) in properties)
            {
                var token = $"$({k})";
                if (result.Contains(token, StringComparison.OrdinalIgnoreCase))
                {
                    result = result.Replace(token, v, StringComparison.OrdinalIgnoreCase);
                    changed = true;
                }
            }
            if (!changed)
            {
                break;
            }
        }

        return result;
    }

    private static Dictionary<string, string> LoadCentralPackageVersions(
        string projectDirectory,
        string workspaceBoundaryDir,
        Dictionary<string, string> msbuildProps,
        Dictionary<string, string> conditionEvalProps)
    {
        var versions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in EnumerateAncestorsUpToBoundary(projectDirectory, workspaceBoundaryDir))
        {
            var propsFile = Directory.EnumerateFiles(dir, "*.props", TopDirectoryCaseInsensitive)
                .FirstOrDefault(static f => Path.GetFileName(f).Equals("Directory.Packages.props", StringComparison.OrdinalIgnoreCase));
            if (propsFile is null)
            {
                continue;
            }

            try
            {
                var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var xmlChain = new List<(string Path, XDocument Doc)>();
                CollectXmlRecursive(propsFile, projectDirectory, workspaceBoundaryDir, visited, xmlChain);

                var mergedProps = new Dictionary<string, string>(msbuildProps, StringComparer.OrdinalIgnoreCase);
                foreach (var (k, v) in CollectSimpleMsBuildProperties(xmlChain, conditionEvalProps))
                {
                    mergedProps[k] = v;
                }

                // Second expansion pass so properties referencing both project and Directory.Packages.props values resolve cleanly.
                for (var pass = 0; pass < 2; pass++)
                {
                    var changed = false;
                    foreach (var key in mergedProps.Keys.ToArray())
                    {
                        var cur = mergedProps[key];
                        if (!cur.Contains("$(", StringComparison.Ordinal) ||
                            cur.Contains($"$({key})", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var exp = ExpandSimpleProperties(cur, mergedProps);
                        if (!string.Equals(exp, cur, StringComparison.Ordinal))
                        {
                            mergedProps[key] = exp;
                            changed = true;
                        }
                    }

                    if (!changed)
                    {
                        break;
                    }
                }

                var evalPropsForConditions = new Dictionary<string, string>(mergedProps, StringComparer.OrdinalIgnoreCase);
                foreach (var (k, v) in conditionEvalProps)
                {
                    evalPropsForConditions[k] = v;
                }

                foreach (var (_, doc) in xmlChain)
                {
                    foreach (var el in doc.Descendants())
                    {
                        if (IsInsideMsBuildTarget(el) ||
                            !el.Name.LocalName.Equals("PackageVersion", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        if (EvaluateElementConditionChain(el, evalPropsForConditions) == MsBuildConditionResult.False)
                        {
                            continue;
                        }

                        var updateId = GetAttributeOrdinalIgnoreCase(el, "Update");
                        var includeId = GetAttributeOrdinalIgnoreCase(el, "Include");
                        var id = includeId ?? updateId;
                        var ver = GetAttributeOrdinalIgnoreCase(el, "Version")
                                  ?? el.Elements().FirstOrDefault(static c => c.Name.LocalName.Equals("Version", StringComparison.OrdinalIgnoreCase))?.Value;
                        if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(ver))
                        {
                            var expandedVer = ExpandSimpleProperties(ver.Trim(), mergedProps);
                            if (updateId is not null)
                            {
                                versions[id.Trim()] = expandedVer;
                            }
                            else
                            {
                                versions.TryAdd(id.Trim(), expandedVer);
                            }
                        }
                    }
                }
            }
            catch (XmlException)
            {
                // Ignore unreadable optional props here
            }
            break;
        }

        return versions;
    }

    internal static List<(string Path, XDocument Doc)> LoadProjectXmlChain(string csprojPath, string workspaceBoundaryDir)
    {
        var projDir = Path.GetDirectoryName(csprojPath)!;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<(string Path, XDocument Doc)>();

        // 1. Auto-imported nearest Directory.Build.props
        var autoDirProps = FindNearestAncestorFile(projDir, workspaceBoundaryDir, "Directory.Build.props");
        if (autoDirProps is not null)
        {
            CollectXmlRecursive(autoDirProps, projDir, workspaceBoundaryDir, visited, ordered);
        }

        // 2. Project file + explicit <Import Project="..." />
        CollectXmlRecursive(csprojPath, projDir, workspaceBoundaryDir, visited, ordered);

        // 3. Auto-imported nearest Directory.Build.targets
        var autoDirTargets = FindNearestAncestorFile(projDir, workspaceBoundaryDir, "Directory.Build.targets");
        if (autoDirTargets is not null)
        {
            CollectXmlRecursive(autoDirTargets, projDir, workspaceBoundaryDir, visited, ordered);
        }

        return ordered;
    }

    private static void CollectXmlRecursive(
        string xmlFilePath,
        string projectDir,
        string workspaceBoundaryDir,
        HashSet<string> visited,
        List<(string Path, XDocument Doc)> ordered)
    {
        var full = Path.GetFullPath(xmlFilePath);
        if (!visited.Add(full) || !File.Exists(full))
        {
            return;
        }

        var doc = LoadXmlSafe(full);
        var thisDir = Path.GetDirectoryName(full)!;

        if (doc.Root is not null)
        {
            foreach (var importEl in doc.Root.Elements().Where(static e => e.Name.LocalName.Equals("Import", StringComparison.OrdinalIgnoreCase)))
            {
                var rawProj = GetAttributeOrdinalIgnoreCase(importEl, "Project");
                var resolved = TryResolveImportPath(rawProj, thisDir, projectDir, workspaceBoundaryDir);
                if (resolved is not null && File.Exists(resolved))
                {
                    CollectXmlRecursive(resolved, projectDir, workspaceBoundaryDir, visited, ordered);
                }
            }
        }

        ordered.Add((full, doc));
    }

    private static string? TryResolveImportPath(
        string? rawProjectAttr,
        string currentXmlDir,
        string projectDir,
        string workspaceBoundaryDir)
    {
        if (string.IsNullOrWhiteSpace(rawProjectAttr))
        {
            return null;
        }

        var expanded = rawProjectAttr.Trim()
            .Replace("$(MSBuildThisFileDirectory)", currentXmlDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            .Replace("$(MSBuildProjectDirectory)", projectDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            .Replace("$(ProjectDir)", projectDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            .Replace("$(SolutionDir)", workspaceBoundaryDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        if (expanded.Contains("GetPathOfFileAbove", StringComparison.OrdinalIgnoreCase))
        {
            var aboveFileName = TryExtractGetPathOfFileAboveFileName(expanded);
            if (!string.IsNullOrEmpty(aboveFileName))
            {
                var parent = Directory.GetParent(currentXmlDir)?.FullName;
                return parent is not null ? FindNearestAncestorFile(parent, workspaceBoundaryDir, aboveFileName) : null;
            }

            return null;
        }

        if (expanded.Contains("$(", StringComparison.Ordinal) || IsUnsafeUncOrDevicePath(expanded))
        {
            return null;
        }

        var normalized = expanded
            .Replace('\\', Path.DirectorySeparatorChar)
            .Replace('/', Path.DirectorySeparatorChar);
        try
        {
            return Path.GetFullPath(Path.Combine(currentXmlDir, normalized));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    internal static bool IsUnsafeUncOrDevicePath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return false;
        }

        var trimmed = rawPath.Trim();
        if (trimmed.Length >= 2 && IsPathSeparatorChar(trimmed[0]) && IsPathSeparatorChar(trimmed[1]))
        {
            return true;
        }

        return trimmed.Length >= 4 &&
               IsPathSeparatorChar(trimmed[0]) &&
               trimmed[1] == '?' &&
               trimmed[2] == '?' &&
               IsPathSeparatorChar(trimmed[3]);
    }

    private static bool IsPathSeparatorChar(char ch) => ch is '\\' or '/';

    internal static StringComparer FileSystemPathComparer =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

    internal static string TryCanonicalizeDirectoryForCycleGuard(string dirPath)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dirPath));
        try
        {
            var info = new DirectoryInfo(full);
            var target = info.ResolveLinkTarget(returnFinalTarget: true);
            if (target is not null)
            {
                return Path.TrimEndingDirectorySeparator(Path.GetFullPath(target.FullName));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Fall back to lexical full path when link target cannot be resolved.
        }

        return full;
    }

    private static string? FindNearestAncestorFile(string startDir, string boundaryDir, string fileName)
    {
        foreach (var dir in EnumerateAncestorsUpToBoundary(startDir, boundaryDir))
        {
            var match = Directory.EnumerateFiles(dir, "*.*", SearchOption.TopDirectoryOnly)
                .FirstOrDefault(f => Path.GetFileName(f).Equals(fileName, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return Path.GetFullPath(match);
            }
        }
        return null;
    }

    private static string? TryExtractGetPathOfFileAboveFileName(string expr)
    {
        var idx = expr.IndexOf("GetPathOfFileAbove", StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
        {
            return null;
        }

        var openParen = expr.IndexOf('(', idx);
        if (openParen < 0)
        {
            return null;
        }

        var firstQuote = expr.IndexOf('\'', openParen + 1);
        if (firstQuote < 0)
        {
            return null;
        }

        var secondQuote = expr.IndexOf('\'', firstQuote + 1);
        if (secondQuote <= firstQuote + 1)
        {
            return null;
        }

        var fileName = expr[(firstQuote + 1)..secondQuote].Trim();
        return string.IsNullOrWhiteSpace(fileName) || fileName.Contains("$(", StringComparison.Ordinal)
            ? null
            : fileName;
    }

    internal static string FindWorkspaceBoundary(string startDir)
    {
        var fullStart = Path.TrimEndingDirectorySeparator(Path.GetFullPath(startDir));
        var tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));

        var current = fullStart;
        var highestAllowed = fullStart;

        while (!string.IsNullOrEmpty(current))
        {
            if (current.Equals(tempRoot, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            highestAllowed = current;

            var dotGitPath = Path.Combine(current, ".git");
            if (Directory.Exists(dotGitPath) || File.Exists(dotGitPath))
            {
                return current;
            }

            var parentDir = Directory.GetParent(current)?.FullName;
            if (string.IsNullOrEmpty(parentDir))
            {
                break;
            }

            var parent = Path.TrimEndingDirectorySeparator(parentDir);
            if (string.IsNullOrEmpty(parent) || parent.Equals(current, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }
            current = parent;
        }

        return highestAllowed;
    }

    internal static IEnumerable<string> EnumerateAncestorsUpToBoundary(string startDir, string boundaryDir)
    {
        var cur = Path.TrimEndingDirectorySeparator(Path.GetFullPath(startDir));
        var bound = Path.TrimEndingDirectorySeparator(Path.GetFullPath(boundaryDir));

        while (!string.IsNullOrEmpty(cur))
        {
            yield return cur;
            if (cur.Equals(bound, StringComparison.OrdinalIgnoreCase))
            {
                yield break;
            }

            var parentDir = Directory.GetParent(cur)?.FullName;
            if (string.IsNullOrEmpty(parentDir))
            {
                yield break;
            }

            var parent = Path.TrimEndingDirectorySeparator(parentDir);
            if (string.IsNullOrEmpty(parent) || parent.Equals(cur, StringComparison.OrdinalIgnoreCase))
            {
                yield break;
            }
            cur = parent;
        }
    }

    internal static IReadOnlyList<string> CollectProjectCSharpFiles(
        string projectDirectory,
        bool enableDefaultCompileItems,
        IEnumerable<(string? RawInclude, string? RawExclude, string? RawRemove, string XmlDirectory)> compileDirectives,
        string workspaceBoundaryDir,
        Dictionary<string, string> msbuildProps)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (enableDefaultCompileItems && Directory.Exists(projectDirectory))
        {
            foreach (var csFile in EnumerateNonBuildFiles(projectDirectory, "*.cs", excludeNestedProjectDirectories: true))
            {
                files.Add(Path.GetFullPath(csFile));
            }
        }

        foreach (var (rawInclude, rawExclude, rawRemove, xmlDir) in compileDirectives)
        {
            if (!string.IsNullOrWhiteSpace(rawInclude))
            {
                var added = ResolveCompilePatternFiles(rawInclude, xmlDir, projectDirectory, workspaceBoundaryDir, msbuildProps);
                if (!string.IsNullOrWhiteSpace(rawExclude))
                {
                    var excluded = new HashSet<string>(
                        ResolveCompilePatternFiles(rawExclude, xmlDir, projectDirectory, workspaceBoundaryDir, msbuildProps),
                        StringComparer.OrdinalIgnoreCase);
                    added = added.Where(f => !excluded.Contains(f));
                }

                foreach (var f in added)
                {
                    files.Add(f);
                }
            }

            if (!string.IsNullOrWhiteSpace(rawRemove))
            {
                foreach (var removed in ResolveCompilePatternFiles(rawRemove, xmlDir, projectDirectory, workspaceBoundaryDir, msbuildProps))
                {
                    files.Remove(removed);
                }
            }
        }

        return files
            .OrderBy(static f => f, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static IEnumerable<string> ResolveCompilePatternFiles(
        string rawPatterns,
        string xmlDir,
        string projectDirectory,
        string workspaceBoundaryDir,
        Dictionary<string, string> msbuildProps)
    {
        foreach (var rawPiece in rawPatterns.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var expanded = ExpandSimpleProperties(rawPiece, msbuildProps)
                .Replace("$(MSBuildThisFileDirectory)", xmlDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                .Replace("$(MSBuildProjectDirectory)", projectDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                .Replace("$(ProjectDir)", projectDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                .Replace("$(SolutionDir)", workspaceBoundaryDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

            if (string.IsNullOrWhiteSpace(expanded) ||
                expanded.Contains("$(", StringComparison.Ordinal) ||
                expanded.Contains("@(", StringComparison.Ordinal) ||
                IsUnsafeUncOrDevicePath(expanded))
            {
                continue;
            }

            var normalized = expanded
                .Replace('\\', Path.DirectorySeparatorChar)
                .Replace('/', Path.DirectorySeparatorChar);

            var firstWildIdx = normalized.IndexOfAny(['*', '?']);
            if (firstWildIdx < 0)
            {
                string candidate;
                try
                {
                    candidate = Path.GetFullPath(Path.Combine(xmlDir, normalized));
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    continue;
                }

                if (candidate.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && File.Exists(candidate))
                {
                    yield return candidate;
                }
                continue;
            }

            var lastSepBeforeWild = normalized.LastIndexOf(Path.DirectorySeparatorChar, firstWildIdx);
            string baseDir;
            try
            {
                if (lastSepBeforeWild < 0)
                {
                    baseDir = Path.GetFullPath(xmlDir);
                }
                else
                {
                    var prefixSlice = lastSepBeforeWild == 0
                        ? normalized[..1]
                        : lastSepBeforeWild == 2 && normalized[1] == ':'
                            ? normalized[..3]
                            : normalized[..lastSepBeforeWild];
                    baseDir = Path.GetFullPath(Path.Combine(xmlDir, prefixSlice));
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            if (!Directory.Exists(baseDir))
            {
                continue;
            }

            var relPattern = (lastSepBeforeWild < 0 ? normalized : normalized[(lastSepBeforeWild + 1)..])
                .Replace(Path.DirectorySeparatorChar, '/');
            var patSegs = relPattern.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (patSegs.Length == 0)
            {
                continue;
            }

            if (patSegs.Length == 1 && patSegs[0] != "**")
            {
                IEnumerable<string> matchedFiles;
                try
                {
                    matchedFiles = Directory.EnumerateFiles(baseDir, patSegs[0], TopDirectoryCaseInsensitive);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    continue;
                }

                foreach (var f in matchedFiles)
                {
                    if (f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                    {
                        yield return Path.GetFullPath(f);
                    }
                }
                continue;
            }

            foreach (var cs in EnumerateNonBuildFiles(baseDir, "*.cs", excludeNestedProjectDirectories: true))
            {
                var fullCs = Path.GetFullPath(cs);
                var relCs = Path.GetRelativePath(baseDir, fullCs)
                    .Replace(Path.DirectorySeparatorChar, '/')
                    .Replace(Path.AltDirectorySeparatorChar, '/');
                var pathSegs = relCs.Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (MatchesGlobSegments(pathSegs, patSegs))
                {
                    yield return fullCs;
                }
            }
        }
    }

    private static bool MatchesGlobSegments(string[] pathSegs, string[] patSegs)
    {
        var pLen = pathSegs.Length;
        var gLen = patSegs.Length;
        var dp = new bool[pLen + 1, gLen + 1];
        dp[pLen, gLen] = true;

        for (var gi = gLen - 1; gi >= 0; gi--)
        {
            if (patSegs[gi] == "**")
            {
                dp[pLen, gi] = dp[pLen, gi + 1];
            }
        }

        for (var pi = pLen - 1; pi >= 0; pi--)
        {
            for (var gi = gLen - 1; gi >= 0; gi--)
            {
                var pat = patSegs[gi];
                if (pat == "**")
                {
                    dp[pi, gi] = dp[pi, gi + 1] || dp[pi + 1, gi];
                }
                else if (System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pat, pathSegs[pi], ignoreCase: true))
                {
                    dp[pi, gi] = dp[pi + 1, gi + 1];
                }
            }
        }

        return dp[0, 0];
    }

    internal static IEnumerable<string> EnumerateNonBuildFiles(
        string rootDir,
        string searchPattern,
        bool excludeNestedProjectDirectories = false)
    {
        var visitedDirs = new HashSet<string>(FileSystemPathComparer);
        var stack = new Stack<string>();
        var fullRoot = Path.GetFullPath(rootDir);
        visitedDirs.Add(TryCanonicalizeDirectoryForCycleGuard(fullRoot));
        stack.Push(fullRoot);

        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(dir, searchPattern, TopDirectoryCaseInsensitive);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files)
            {
                yield return file;
            }

            IEnumerable<string> subDirs;
            try
            {
                subDirs = Directory.EnumerateDirectories(dir, "*", SearchOption.TopDirectoryOnly);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var sub in subDirs)
            {
                var name = Path.GetFileName(sub);
                if (name.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals(".vs", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var canonicalSub = TryCanonicalizeDirectoryForCycleGuard(sub);
                if (!visitedDirs.Add(canonicalSub))
                {
                    continue;
                }

                if (excludeNestedProjectDirectories)
                {
                    try
                    {
                        if (Directory.EnumerateFiles(sub, "*.csproj", TopDirectoryCaseInsensitive).Any())
                        {
                            continue;
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        continue;
                    }
                }

                stack.Push(sub);
            }
        }
    }

    private static XDocument LoadXmlSafe(string filePath)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
        };
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var reader = XmlReader.Create(fs, settings);
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo);
    }

    private static (int? Line, int? Column) GetXmlLocation(XObject? node)
    {
        if (node is IXmlLineInfo info && info.HasLineInfo() && info.LineNumber >= 1)
        {
            var col = info.LinePosition >= 1 ? info.LinePosition : (int?)null;
            return (info.LineNumber, col);
        }

        return (null, null);
    }

    internal static string? GetAttributeOrdinalIgnoreCase(XElement element, string attributeName) =>
        element.Attributes()
            .FirstOrDefault(a => a.Name.LocalName.Equals(attributeName, StringComparison.OrdinalIgnoreCase))
            ?.Value;
}
