using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using SptIl2CppDoctor.Analyzers;
using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Models;
using DoctorSeverity = SptIl2CppDoctor.Core.Models.DiagnosticSeverity;
using RoslynSeverity = Microsoft.CodeAnalysis.DiagnosticSeverity;

namespace SptIl2CppDoctor.Core.Analysis;

public static class UnifiedEngineScanner
{
    private static readonly Lazy<List<MetadataReference>> CoreFrameworkReferences = new(
        LoadCoreFrameworkReferences,
        LazyThreadSafetyMode.ExecutionAndPublication);

    public static DoctorReport Scan(string targetPath, string? spt5Dir = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);

        // 1. Direct .dll file scan
        if (File.Exists(targetPath) && targetPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            return ScanCompiledAssembliesOnly([Path.GetFullPath(targetPath)], spt5Dir);
        }

        // 2. Project/solution manifest or directory containing manifests
        if (ProjectHealthAnalyzer.TryDiscoverProjects(targetPath, out var projects, out var workspaceBoundaryDir, out var projectError))
        {
            var projectReport = ProjectHealthAnalyzer.Analyze(targetPath, spt5Dir);
            var combinedScanned = new List<string>(projectReport.ScannedAssemblies);
            var combinedDiagnostics = new List<DoctorDiagnostic>(projectReport.Diagnostics);

            var builtDlls = new List<string>();
            var builtDllByCsproj = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var seenDllPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var proj in projects)
            {
                if (proj.IsDedicatedServerMod)
                {
                    continue;
                }

                var builtDll = TryFindCompiledProjectDll(proj, workspaceBoundaryDir);
                if (builtDll is not null)
                {
                    builtDllByCsproj[proj.CsprojPath] = builtDll;
                    if (seenDllPaths.Add(builtDll))
                    {
                        builtDlls.Add(builtDll);
                        combinedScanned.Add(builtDll);
                    }
                }
                else
                {
                    combinedDiagnostics.Add(new DoctorDiagnostic(
                        RuleId: RuleIds.UnbuiltProjectAssembly,
                        Severity: DoctorSeverity.Info,
                        Certainty: DiagnosticCertainty.ManualCheck,
                        Message: $"No compiled output assembly '{proj.AssemblyName}.dll' was found on disk for '{proj.ProjectName}'; ran manifest and in-memory C# source checks only.",
                        RecommendedFix: $"Run 'dotnet build' on '{Path.GetFileName(proj.CsprojPath)}' (or pass the compiled .dll path) to include binary RVA, .pdata, and API diff checks.",
                        AssemblyName: proj.ProjectName,
                        AssemblyPath: proj.CsprojPath,
                        SourceType: null,
                        SourceMember: null,
                        TargetAssembly: null,
                        TargetType: null,
                        TargetMember: null));
                }
            }

            var capabilities = projectReport.Capabilities;
            PatchResolutionSummary? patchSummary = null;
            var engineAPatchFindings = new HashSet<(string AssemblyName, string RuleId, string SourceType)>();

            if (builtDlls.Count > 0)
            {
                var patchReport = PatchSafetyAnalyzer.Analyze(builtDlls, spt5Dir);
                capabilities = patchReport.Capabilities;
                patchSummary = patchReport.PatchResolution;
                AppendUniqueDiagnostics(combinedDiagnostics, patchReport.Diagnostics);

                foreach (var d in patchReport.Diagnostics)
                {
                    if (IsSharedPatchRuleId(d.RuleId) && !string.IsNullOrWhiteSpace(d.SourceType))
                    {
                        engineAPatchFindings.Add((d.AssemblyName, d.RuleId, d.SourceType!));
                    }
                }

                if (!string.IsNullOrWhiteSpace(spt5Dir))
                {
                    var diffReport = BinaryApiDiffer.Analyze(builtDlls, spt5Dir);
                    AppendUniqueDiagnostics(combinedDiagnostics, diffReport.Diagnostics);
                }
            }

            // Engine B: In-memory Roslyn semantic analysis (SPTIL001-SPTIL017) for SPT 5.0 net10.0 client projects
            foreach (var proj in projects)
            {
                if (proj.IsDedicatedServerMod)
                {
                    continue;
                }

                var roslynDiagnostics = AnalyzeProjectWithRoslynInMemory(
                    proj,
                    workspaceBoundaryDir,
                    spt5Dir,
                    builtDllByCsproj,
                    engineAPatchFindings);
                AppendUniqueDiagnostics(combinedDiagnostics, roslynDiagnostics);
            }

            return new DoctorReport(
                Command: "scan",
                ScannedAssemblies: combinedScanned,
                Capabilities: capabilities,
                PatchResolution: patchSummary,
                Diagnostics: combinedDiagnostics);
        }

        // 3. Directory containing only compiled .dll assemblies (e.g. BepInEx/plugins/mymod)
        if (Directory.Exists(targetPath))
        {
            var dlls = Directory.EnumerateFiles(targetPath, "*.dll", SearchOption.TopDirectoryOnly)
                .Select(Path.GetFullPath)
                .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (dlls.Length > 0)
            {
                return ScanCompiledAssembliesOnly(dlls, spt5Dir);
            }

            throw new IOException($"Directory '{targetPath}' contains zero .sln, .slnx, .csproj, or .dll files to scan.");
        }

        throw new IOException(projectError ?? $"Target path '{targetPath}' could not be resolved as a .sln, .slnx, .csproj, .dll, or directory.");
    }

    private static DoctorReport ScanCompiledAssembliesOnly(IReadOnlyList<string> dllPaths, string? spt5Dir)
    {
        var patchReport = PatchSafetyAnalyzer.Analyze(dllPaths, spt5Dir);
        var diagnostics = new List<DoctorDiagnostic>(patchReport.Diagnostics);

        if (!string.IsNullOrWhiteSpace(spt5Dir))
        {
            var diffReport = BinaryApiDiffer.Analyze(dllPaths, spt5Dir);
            AppendUniqueDiagnostics(diagnostics, diffReport.Diagnostics);
        }

        return new DoctorReport(
            Command: "scan",
            ScannedAssemblies: dllPaths,
            Capabilities: patchReport.Capabilities,
            PatchResolution: patchReport.PatchResolution,
            Diagnostics: diagnostics);
    }

    private static List<DoctorDiagnostic> AnalyzeProjectWithRoslynInMemory(
        ProjectHealthAnalyzer.DiscoveredProject project,
        string workspaceBoundaryDir,
        string? spt5Dir,
        IReadOnlyDictionary<string, string> builtDllByCsproj,
        HashSet<(string AssemblyName, string RuleId, string SourceType)> engineAPatchFindings)
    {
        List<(string Path, XDocument Doc)> xmlChain;
        try
        {
            xmlChain = ProjectHealthAnalyzer.LoadProjectXmlChain(project.CsprojPath, workspaceBoundaryDir);
        }
        catch (Exception ex) when (ex is IOException or XmlException)
        {
            return [];
        }

        var msbuildProps = ProjectHealthAnalyzer.CollectSimpleMsBuildProperties(xmlChain);
        var tfms = new List<string>();
        var packageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var assemblyRefNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hintPaths = new List<string>();
        var projectRefPaths = new List<string>();
        var extraCompileFiles = new List<string>();
        var preprocessorSymbols = new HashSet<string>(StringComparer.Ordinal) { "TRACE", "RELEASE" };
        var enableDefaultCompileItems = true;

        foreach (var (xmlPath, doc) in xmlChain)
        {
            var xmlDir = Path.GetDirectoryName(xmlPath)!;
            foreach (var el in doc.Descendants())
            {
                var local = el.Name.LocalName;
                if (local.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase) ||
                    local.Equals("TargetFrameworks", StringComparison.OrdinalIgnoreCase))
                {
                    var expanded = ProjectHealthAnalyzer.ExpandSimpleProperties(el.Value, msbuildProps);
                    foreach (var piece in expanded.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (!piece.Contains("$(", StringComparison.Ordinal))
                        {
                            tfms.Add(piece);
                        }
                    }
                }
                else if (local.Equals("EnableDefaultCompileItems", StringComparison.OrdinalIgnoreCase))
                {
                    var val = ProjectHealthAnalyzer.ExpandSimpleProperties(el.Value.Trim(), msbuildProps);
                    if (bool.TryParse(val, out var parsedDefault))
                    {
                        enableDefaultCompileItems = parsedDefault;
                    }
                }
                else if (local.Equals("DefineConstants", StringComparison.OrdinalIgnoreCase) &&
                         ProjectHealthAnalyzer.GetAttributeOrdinalIgnoreCase(el, "Condition") is null &&
                         (el.Parent is null || ProjectHealthAnalyzer.GetAttributeOrdinalIgnoreCase(el.Parent, "Condition") is null))
                {
                    var expanded = ProjectHealthAnalyzer.ExpandSimpleProperties(el.Value, msbuildProps);
                    foreach (var sym in expanded.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (!sym.Contains("$(", StringComparison.Ordinal))
                        {
                            preprocessorSymbols.Add(sym);
                        }
                    }
                }
                else if (local.Equals("PackageReference", StringComparison.OrdinalIgnoreCase))
                {
                    var id = ProjectHealthAnalyzer.GetAttributeOrdinalIgnoreCase(el, "Include")
                             ?? ProjectHealthAnalyzer.GetAttributeOrdinalIgnoreCase(el, "Update");
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        packageIds.Add(id.Trim());
                    }
                }
                else if (local.Equals("Reference", StringComparison.OrdinalIgnoreCase))
                {
                    var inc = ProjectHealthAnalyzer.GetAttributeOrdinalIgnoreCase(el, "Include");
                    if (!string.IsNullOrWhiteSpace(inc))
                    {
                        assemblyRefNames.Add(MethodAddressDb.NormalizeShortAssemblyName(inc.Trim()));
                    }

                    var hintEl = el.Elements().FirstOrDefault(static c => c.Name.LocalName.Equals("HintPath", StringComparison.OrdinalIgnoreCase));
                    if (hintEl is not null && !string.IsNullOrWhiteSpace(hintEl.Value))
                    {
                        var resolvedHint = TryResolveManifestPath(hintEl.Value, xmlDir, project.ProjectDirectory, workspaceBoundaryDir, msbuildProps);
                        if (resolvedHint is not null && File.Exists(resolvedHint))
                        {
                            hintPaths.Add(resolvedHint);
                        }
                    }
                }
                else if (local.Equals("ProjectReference", StringComparison.OrdinalIgnoreCase))
                {
                    var inc = ProjectHealthAnalyzer.GetAttributeOrdinalIgnoreCase(el, "Include");
                    var resolvedProj = TryResolveManifestPath(inc, xmlDir, project.ProjectDirectory, workspaceBoundaryDir, msbuildProps);
                    if (resolvedProj is not null && File.Exists(resolvedProj))
                    {
                        projectRefPaths.Add(resolvedProj);
                    }
                }
                else if (local.Equals("Compile", StringComparison.OrdinalIgnoreCase))
                {
                    var inc = ProjectHealthAnalyzer.GetAttributeOrdinalIgnoreCase(el, "Include");
                    if (!string.IsNullOrWhiteSpace(inc) && !inc.Contains('*', StringComparison.Ordinal))
                    {
                        var resolvedCompile = TryResolveManifestPath(inc, xmlDir, project.ProjectDirectory, workspaceBoundaryDir, msbuildProps);
                        if (resolvedCompile is not null && File.Exists(resolvedCompile))
                        {
                            extraCompileFiles.Add(resolvedCompile);
                        }
                    }
                }
            }
        }

        // Skip unported 4.1 Mono projects (avoids IErrorTypeSymbol cascades per locked architecture decision)
        if (!tfms.Any(ProjectHealthAnalyzer.IsNet10TargetFramework))
        {
            return [];
        }

        var declaresIl2CppClientReferences =
            packageIds.Any(static id =>
                id.Equals("BepInEx.Unity.IL2CPP", StringComparison.OrdinalIgnoreCase) ||
                id.Equals("SPTushonka.Modules", StringComparison.OrdinalIgnoreCase) ||
                id.StartsWith("Il2CppInterop.", StringComparison.OrdinalIgnoreCase) ||
                id.Equals("UnityEngine.Modules.IL2CPP", StringComparison.OrdinalIgnoreCase)) ||
            assemblyRefNames.Any(static name =>
                name.Equals("BepInEx.Unity.IL2CPP", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Il2CppInterop.", StringComparison.OrdinalIgnoreCase));

        if (!declaresIl2CppClientReferences)
        {
            return [];
        }

        var sourceFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (enableDefaultCompileItems && Directory.Exists(project.ProjectDirectory))
        {
            foreach (var csFile in ProjectHealthAnalyzer.EnumerateNonBuildFiles(project.ProjectDirectory, "*.cs"))
            {
                sourceFiles.Add(Path.GetFullPath(csFile));
            }
        }

        foreach (var extra in extraCompileFiles)
        {
            sourceFiles.Add(Path.GetFullPath(extra));
        }

        if (sourceFiles.Count == 0)
        {
            return [];
        }

        var references = BuildProjectMetadataReferences(
            project,
            workspaceBoundaryDir,
            spt5Dir,
            hintPaths,
            projectRefPaths,
            builtDllByCsproj);

        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview, preprocessorSymbols: preprocessorSymbols);
        var syntaxTrees = sourceFiles
            .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase)
            .Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path), parseOptions, path: path))
            .ToArray();

        var compilation = CSharpCompilation.Create(
            assemblyName: project.AssemblyName,
            syntaxTrees: syntaxTrees,
            references: references,
            options: new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                allowUnsafe: true));

        Exception? analyzerException = null;
        var analyzers = CreateEngineBAnalyzers();
        var withAnalyzers = compilation.WithAnalyzers(
            analyzers,
            new CompilationWithAnalyzersOptions(
                options: new AnalyzerOptions([]),
                onAnalyzerException: (ex, _, _) => analyzerException ??= ex,
                concurrentAnalysis: true,
                logAnalyzerExecutionTime: false,
                reportSuppressedDiagnostics: false));

        var rawDiagnostics = withAnalyzers.GetAnalyzerDiagnosticsAsync().GetAwaiter().GetResult();
        if (analyzerException is not null)
        {
            throw new InvalidOperationException(
                $"Roslyn analyzer threw an unhandled exception while scanning '{project.CsprojPath}'.",
                analyzerException);
        }

        if (rawDiagnostics.IsEmpty)
        {
            return [];
        }

        var semanticModels = new Dictionary<SyntaxTree, SemanticModel>();
        var orderedRaw = rawDiagnostics
            .OrderBy(static d => d.Location.SourceTree?.FilePath ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static d => d.Location.SourceSpan.Start)
            .ThenBy(static d => d.Id, StringComparer.Ordinal)
            .ToArray();

        var results = new List<DoctorDiagnostic>(orderedRaw.Length);
        foreach (var diag in orderedRaw)
        {
            var (sourceType, sourceMember) = ResolveSourceSymbolContext(compilation, semanticModels, diag.Location);
            if (IsSharedPatchRuleId(diag.Id) &&
                sourceType is not null &&
                engineAPatchFindings.Contains((project.AssemblyName, diag.Id, sourceType)))
            {
                continue;
            }

            var severity = MapSeverity(diag.Severity);
            var descriptor = RuleCatalog.GetOrCreate(diag.Id, severity, DiagnosticCertainty.ConfirmedTrap);
            var locationPath = diag.Location.IsInSource && !string.IsNullOrWhiteSpace(diag.Location.SourceTree?.FilePath)
                ? diag.Location.SourceTree!.FilePath
                : project.CsprojPath;

            results.Add(new DoctorDiagnostic(
                RuleId: diag.Id,
                Severity: severity,
                Certainty: descriptor.DefaultCertainty,
                Message: diag.GetMessage(CultureInfo.InvariantCulture),
                RecommendedFix: null,
                AssemblyName: project.AssemblyName,
                AssemblyPath: locationPath,
                SourceType: sourceType,
                SourceMember: sourceMember,
                TargetAssembly: null,
                TargetType: null,
                TargetMember: null));
        }

        return results;
    }

    private static ImmutableArray<DiagnosticAnalyzer> CreateEngineBAnalyzers() =>
    [
        new PluginLifecycleAnalyzer(),
        new BepInDependencyAnalyzer(),
        new HarmonyPatchSafetyAnalyzer(),
        new ClassInjectionAnalyzer(),
        new Il2CppTypeBoundaryAnalyzer(),
        new AddDisposableAnalyzer(),
        new Il2CppValueTypeMutationAnalyzer(),
        new NativeJsonModelAnalyzer(),
    ];

    private static List<MetadataReference> BuildProjectMetadataReferences(
        ProjectHealthAnalyzer.DiscoveredProject project,
        string workspaceBoundaryDir,
        string? spt5Dir,
        IReadOnlyList<string> hintPaths,
        IReadOnlyList<string> projectRefPaths,
        IReadOnlyDictionary<string, string> builtDllByCsproj)
    {
        var references = new List<MetadataReference>(CoreFrameworkReferences.Value.Count + 64);
        var seenFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var coreRef in CoreFrameworkReferences.Value)
        {
            if (coreRef is PortableExecutableReference { FilePath: { } fp })
            {
                seenFileNames.Add(Path.GetFileName(fp));
            }
            references.Add(coreRef);
        }

        void TryAddDll(string dllPath)
        {
            if (!File.Exists(dllPath))
            {
                return;
            }

            var fileName = Path.GetFileName(dllPath);
            if (fileName.Equals("dobby.dll", StringComparison.OrdinalIgnoreCase) ||
                !seenFileNames.Add(fileName))
            {
                return;
            }

            references.Add(MetadataReference.CreateFromFile(dllPath));
        }

        foreach (var hint in hintPaths)
        {
            TryAddDll(hint);
        }

        foreach (var projRefCsproj in projectRefPaths)
        {
            if (builtDllByCsproj.TryGetValue(projRefCsproj, out var builtRefDll))
            {
                TryAddDll(builtRefDll);
                continue;
            }

            var refProjDir = Path.GetDirectoryName(projRefCsproj)!;
            var refName = Path.GetFileNameWithoutExtension(projRefCsproj);
            var fallbackRef = new ProjectHealthAnalyzer.DiscoveredProject(projRefCsproj, refName, refName, refProjDir, false);
            if (TryFindCompiledProjectDll(fallbackRef, workspaceBoundaryDir) is { } discoveredRefDll)
            {
                TryAddDll(discoveredRefDll);
            }
        }

        if (!string.IsNullOrWhiteSpace(spt5Dir) && Directory.Exists(spt5Dir))
        {
            string[] candidateDirs =
            [
                Path.Combine(spt5Dir, "BepInEx", "core"),
                Path.Combine(spt5Dir, "BepInEx", "plugins", "sptushonka"),
                Path.Combine(spt5Dir, "BepInEx", "interop"),
                spt5Dir,
            ];

            foreach (var dir in candidateDirs)
            {
                if (!Directory.Exists(dir))
                {
                    continue;
                }

                foreach (var dll in Directory.EnumerateFiles(dir, "*.dll", SearchOption.TopDirectoryOnly)
                             .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase))
                {
                    if (!Path.GetFileName(dll).Equals("GameAssembly.dll", StringComparison.OrdinalIgnoreCase))
                    {
                        TryAddDll(dll);
                    }
                }
            }
        }

        var assetsJsonPath = Path.Combine(project.ProjectDirectory, "obj", "project.assets.json");
        if (File.Exists(assetsJsonPath))
        {
            TryAppendNuGetAssetsReferences(assetsJsonPath, TryAddDll);
        }

        return references;
    }

    private static void TryAppendNuGetAssetsReferences(string assetsJsonPath, Action<string> addDll)
    {
        try
        {
            using var stream = File.OpenRead(assetsJsonPath);
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;

            if (!root.TryGetProperty("packageFolders", out var foldersObj) ||
                foldersObj.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("targets", out var targetsObj) ||
                targetsObj.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            var packageFolders = foldersObj.EnumerateObject()
                .Select(static p => p.Name)
                .Where(Directory.Exists)
                .ToArray();
            if (packageFolders.Length == 0)
            {
                return;
            }

            JsonElement? net10Target = null;
            foreach (var targetProp in targetsObj.EnumerateObject())
            {
                if (targetProp.Name.StartsWith("net10.0", StringComparison.OrdinalIgnoreCase) &&
                    targetProp.Value.ValueKind == JsonValueKind.Object)
                {
                    net10Target = targetProp.Value;
                    break;
                }
            }

            if (net10Target is not { } selectedTarget)
            {
                return;
            }

            foreach (var pkgProp in selectedTarget.EnumerateObject())
            {
                var slashIdx = pkgProp.Name.IndexOf('/', StringComparison.Ordinal);
                if (slashIdx <= 0 || pkgProp.Value.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var pkgIdLower = pkgProp.Name[..slashIdx].ToLowerInvariant();
                var pkgVerLower = pkgProp.Name[(slashIdx + 1)..].ToLowerInvariant();

                if (!pkgProp.Value.TryGetProperty("compile", out var compileGroup) ||
                    compileGroup.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                foreach (var assetProp in compileGroup.EnumerateObject())
                {
                    if (!assetProp.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var relAsset = assetProp.Name
                        .Replace('/', Path.DirectorySeparatorChar)
                        .Replace('\\', Path.DirectorySeparatorChar);

                    foreach (var folder in packageFolders)
                    {
                        var candidate = Path.Combine(folder, pkgIdLower, pkgVerLower, relAsset);
                        if (File.Exists(candidate))
                        {
                            addDll(candidate);
                            break;
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            // Optional local restore cache fallback only
        }
    }

    private static List<MetadataReference> LoadCoreFrameworkReferences()
    {
        var trusted = (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string) ?? string.Empty;
        var coreLibLocation = typeof(object).Assembly.Location;
        var coreLibDir = string.IsNullOrWhiteSpace(coreLibLocation) ? null : Path.GetDirectoryName(coreLibLocation);

        var references = new List<MetadataReference>();
        var seenFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var path in trusted.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!File.Exists(path))
            {
                continue;
            }

            var fileName = Path.GetFileName(path);
            var inSharedFramework = coreLibDir is not null
                ? string.Equals(Path.GetDirectoryName(path), coreLibDir, StringComparison.OrdinalIgnoreCase)
                : fileName.StartsWith("System.", StringComparison.OrdinalIgnoreCase) ||
                  fileName.Equals("mscorlib.dll", StringComparison.OrdinalIgnoreCase) ||
                  fileName.Equals("netstandard.dll", StringComparison.OrdinalIgnoreCase) ||
                  fileName.Equals("Microsoft.CSharp.dll", StringComparison.OrdinalIgnoreCase);

            if (inSharedFramework && seenFileNames.Add(fileName))
            {
                references.Add(MetadataReference.CreateFromFile(path));
            }
        }

        return references;
    }

    private static string? TryResolveManifestPath(
        string? rawPath,
        string currentXmlDir,
        string projectDir,
        string workspaceBoundaryDir,
        Dictionary<string, string> msbuildProps)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return null;
        }

        var expanded = ProjectHealthAnalyzer.ExpandSimpleProperties(rawPath.Trim(), msbuildProps)
            .Replace("$(MSBuildThisFileDirectory)", currentXmlDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            .Replace("$(MSBuildProjectDirectory)", projectDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            .Replace("$(ProjectDir)", projectDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            .Replace("$(SolutionDir)", workspaceBoundaryDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        if (expanded.Contains("$(", StringComparison.Ordinal))
        {
            return null;
        }

        var normalized = expanded
            .Replace('\\', Path.DirectorySeparatorChar)
            .Replace('/', Path.DirectorySeparatorChar);
        return Path.GetFullPath(Path.Combine(currentXmlDir, normalized));
    }

    private static (string? SourceType, string? SourceMember) ResolveSourceSymbolContext(
        CSharpCompilation compilation,
        Dictionary<SyntaxTree, SemanticModel> semanticModels,
        Location location)
    {
        if (!location.IsInSource || location.SourceTree is not { } tree)
        {
            return (null, null);
        }

        if (!semanticModels.TryGetValue(tree, out var model))
        {
            model = compilation.GetSemanticModel(tree);
            semanticModels[tree] = model;
        }

        var root = tree.GetRoot();
        var node = root.FindNode(location.SourceSpan, getInnermostNodeForTie: true);

        ISymbol? declaredSymbol = null;
        for (var current = node; current is not null; current = current.Parent)
        {
            if (current is VariableDeclaratorSyntax or BaseMethodDeclarationSyntax or BasePropertyDeclarationSyntax or BaseTypeDeclarationSyntax or DelegateDeclarationSyntax)
            {
                declaredSymbol = model.GetDeclaredSymbol(current);
                if (declaredSymbol is not null)
                {
                    break;
                }
            }
        }

        declaredSymbol ??= model.GetEnclosingSymbol(location.SourceSpan.Start);
        if (declaredSymbol is null)
        {
            return (null, null);
        }

        if (declaredSymbol is INamedTypeSymbol directType)
        {
            return (FormatClrMetadataTypeName(directType), null);
        }

        var containingType = declaredSymbol.ContainingType;
        var typeName = containingType is not null ? FormatClrMetadataTypeName(containingType) : null;
        var memberName = declaredSymbol.Kind is SymbolKind.Namespace or SymbolKind.NamedType
            ? null
            : declaredSymbol.Name;

        return (typeName, memberName);
    }

    private static string FormatClrMetadataTypeName(INamedTypeSymbol type)
    {
        var original = type.OriginalDefinition;
        var stack = new Stack<string>();
        for (var cur = original; cur is not null; cur = cur.ContainingType)
        {
            stack.Push(cur.MetadataName);
        }

        var sb = new StringBuilder();
        var ns = original.ContainingNamespace;
        if (ns is not null && !ns.IsGlobalNamespace)
        {
            sb.Append(ns.ToDisplayString());
            sb.Append('.');
        }

        var first = true;
        while (stack.Count > 0)
        {
            if (!first)
            {
                sb.Append('+');
            }

            sb.Append(stack.Pop());
            first = false;
        }

        return sb.ToString();
    }

    private static bool IsSharedPatchRuleId(string ruleId) =>
        ruleId is
            RuleIds.Sptil004RemovedPatchKind or
            RuleIds.Sptil005TripleUnderscoreField or
            RuleIds.Sptil006PatchSignatureMismatch or
            RuleIds.Sptil007SyntheticOrFieldAccessorTarget or
            RuleIds.Sptil008InlinedTarget or
            RuleIds.Sptil009GenericSharedBody;

    private static DoctorSeverity MapSeverity(RoslynSeverity severity) =>
        severity switch
        {
            RoslynSeverity.Error => DoctorSeverity.Error,
            RoslynSeverity.Warning => DoctorSeverity.Warning,
            _ => DoctorSeverity.Info,
        };

    private static string? TryFindCompiledProjectDll(
        ProjectHealthAnalyzer.DiscoveredProject project,
        string workspaceBoundaryDir)
    {
        var fileName = $"{project.AssemblyName}.dll";
        var candidates = new List<string>();

        var binDir = Path.Combine(project.ProjectDirectory, "bin");
        if (Directory.Exists(binDir))
        {
            foreach (var dll in Directory.EnumerateFiles(binDir, fileName, SearchOption.AllDirectories))
            {
                if (!IsReferenceAssemblySubdirectory(dll))
                {
                    candidates.Add(Path.GetFullPath(dll));
                }
            }
        }

        var repoBuildDir = Path.Combine(workspaceBoundaryDir, "Build");
        if (Directory.Exists(repoBuildDir))
        {
            foreach (var dll in Directory.EnumerateFiles(repoBuildDir, fileName, SearchOption.AllDirectories))
            {
                if (!IsReferenceAssemblySubdirectory(dll))
                {
                    candidates.Add(Path.GetFullPath(dll));
                }
            }
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        return candidates
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .ThenByDescending(static p => p.Contains("Release", StringComparison.OrdinalIgnoreCase))
            .ThenBy(static p => p, StringComparer.OrdinalIgnoreCase)
            .First();
    }

    private static bool IsReferenceAssemblySubdirectory(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        while (!string.IsNullOrEmpty(dir))
        {
            var seg = Path.GetFileName(dir);
            if (seg.Equals("ref", StringComparison.OrdinalIgnoreCase) ||
                seg.Equals("refint", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            dir = Path.GetDirectoryName(dir);
        }

        return false;
    }

    private static void AppendUniqueDiagnostics(
        List<DoctorDiagnostic> destination,
        IReadOnlyList<DoctorDiagnostic> additions)
    {
        var existing = new HashSet<DoctorDiagnostic>(destination);
        foreach (var item in additions)
        {
            if (existing.Add(item))
            {
                destination.Add(item);
            }
        }
    }
}
