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
        if (tfms.Count > 0 && tfms.All(IsNet10TargetFramework))
        {
            symbols.Add("NET");
            symbols.Add("NETCOREAPP");
            symbols.Add("NET5_0_OR_GREATER");
            symbols.Add("NET6_0_OR_GREATER");
            symbols.Add("NET7_0_OR_GREATER");
            symbols.Add("NET8_0_OR_GREATER");
            symbols.Add("NET9_0_OR_GREATER");
            symbols.Add("NET10_0_OR_GREATER");
            symbols.Add("NET10_0");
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

    internal static Dictionary<string, string> CollectSimpleMsBuildProperties(List<(string Path, XDocument Doc)> xmlChain)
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
                foreach (var prop in pg.Elements())
                {
                    if (!prop.HasElements)
                    {
                        var propName = prop.Name.LocalName;
                        if (explicitProps.Contains(propName) && IsEmptyDefaultPropertyCondition(prop, propName))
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
        Dictionary<string, string> msbuildProps)
    {
        var items = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, doc) in xmlChain)
        {
            foreach (var ig in doc.Descendants().Where(static e =>
                         e.Name.LocalName.Equals("ItemGroup", StringComparison.OrdinalIgnoreCase) &&
                         !IsInsideMsBuildTarget(e)))
            {
                foreach (var el in ig.Elements())
                {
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
                        var norm = MethodAddressDb.NormalizeShortAssemblyName(itemVal);
                        if (!string.IsNullOrWhiteSpace(norm))
                        {
                            yield return norm;
                        }
                    }
                }
                continue;
            }

            if (!token.Contains("$(", StringComparison.Ordinal) &&
                !token.Contains("@(", StringComparison.Ordinal))
            {
                var norm = MethodAddressDb.NormalizeShortAssemblyName(token);
                if (!string.IsNullOrWhiteSpace(norm))
                {
                    yield return norm;
                }
            }
        }
    }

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
        Dictionary<string, string> msbuildProps)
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
                var doc = LoadXmlSafe(propsFile);
                foreach (var el in doc.Descendants())
                {
                    if (!el.Name.LocalName.Equals("PackageVersion", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var id = GetAttributeOrdinalIgnoreCase(el, "Include") ?? GetAttributeOrdinalIgnoreCase(el, "Update");
                    var ver = GetAttributeOrdinalIgnoreCase(el, "Version");
                    if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(ver))
                    {
                        versions.TryAdd(id.Trim(), ExpandSimpleProperties(ver.Trim(), msbuildProps));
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

        if (expanded.Contains("GetPathOfFileAbove", StringComparison.OrdinalIgnoreCase) &&
            expanded.Contains("Directory.Build.props", StringComparison.OrdinalIgnoreCase))
        {
            var parent = Directory.GetParent(currentXmlDir)?.FullName;
            return parent is not null ? FindNearestAncestorFile(parent, workspaceBoundaryDir, "Directory.Build.props") : null;
        }

        if (expanded.Contains("$(", StringComparison.Ordinal))
        {
            return null;
        }

        var normalized = expanded
            .Replace('\\', Path.DirectorySeparatorChar)
            .Replace('/', Path.DirectorySeparatorChar);
        return Path.GetFullPath(Path.Combine(currentXmlDir, normalized));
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

            if (Directory.Exists(Path.Combine(current, ".git")))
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
                expanded.Contains("@(", StringComparison.Ordinal))
            {
                continue;
            }

            var normalized = expanded
                .Replace('\\', Path.DirectorySeparatorChar)
                .Replace('/', Path.DirectorySeparatorChar);

            var firstWildIdx = normalized.IndexOfAny(['*', '?']);
            if (firstWildIdx < 0)
            {
                var candidate = Path.GetFullPath(Path.Combine(xmlDir, normalized));
                if (candidate.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && File.Exists(candidate))
                {
                    yield return candidate;
                }
                continue;
            }

            var lastSepBeforeWild = normalized.LastIndexOf(Path.DirectorySeparatorChar, firstWildIdx);
            string baseDir;
            if (lastSepBeforeWild < 0)
            {
                baseDir = Path.GetFullPath(xmlDir);
            }
            else
            {
                var prefixSlice = lastSepBeforeWild == 2 && normalized[1] == ':'
                    ? normalized[..3]
                    : normalized[..lastSepBeforeWild];
                baseDir = Path.GetFullPath(Path.Combine(xmlDir, prefixSlice));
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
                foreach (var f in Directory.EnumerateFiles(baseDir, patSegs[0], TopDirectoryCaseInsensitive))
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
        var stack = new Stack<string>();
        stack.Push(Path.GetFullPath(rootDir));

        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            foreach (var file in Directory.EnumerateFiles(dir, searchPattern, TopDirectoryCaseInsensitive))
            {
                yield return file;
            }

            foreach (var sub in Directory.EnumerateDirectories(dir, "*", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(sub);
                if (name.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals(".vs", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (excludeNestedProjectDirectories &&
                    Directory.EnumerateFiles(sub, "*.csproj", TopDirectoryCaseInsensitive).Any())
                {
                    continue;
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
