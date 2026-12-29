using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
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

public static partial class UnifiedEngineScanner
{
    [GeneratedRegex(@"^(?:netstandard\d+\.\d+|netcoreapp\d+\.\d+|net\d+\.\d+(?:-[a-z0-9.]+)?|net\d{2,3})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TfmDirectorySegmentRegex();
    private static readonly Lazy<List<MetadataReference>> CoreFrameworkReferences = new(
        LoadCoreFrameworkReferences,
        LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly AnalyzerOptions CliFullFidelityAnalyzerOptions = new(
        additionalFiles: [],
        optionsProvider: FullCoexistenceAnalyzerConfigOptionsProvider.Instance);

    private static readonly ConcurrentBag<(Assembly Assembly, AssemblyMetadata Metadata)> PinnedRawMetadataOwners = [];

    private static readonly string[] SingleFileFallbackFrameworkAssemblyNames =
    [
        "System.Private.CoreLib",
        "System.Runtime",
        "netstandard",
        "mscorlib",
        "System",
        "System.Core",
        "Microsoft.CSharp",
        "Microsoft.Win32.Primitives",
        "Microsoft.Win32.Registry",
        "System.Buffers",
        "System.Collections",
        "System.Collections.Concurrent",
        "System.Collections.Immutable",
        "System.Collections.NonGeneric",
        "System.Collections.Specialized",
        "System.ComponentModel",
        "System.ComponentModel.Annotations",
        "System.ComponentModel.Primitives",
        "System.ComponentModel.TypeConverter",
        "System.Console",
        "System.Diagnostics.Debug",
        "System.Diagnostics.Process",
        "System.Diagnostics.StackTrace",
        "System.Diagnostics.Tools",
        "System.Diagnostics.Tracing",
        "System.Drawing.Primitives",
        "System.Globalization",
        "System.IO",
        "System.IO.Compression",
        "System.IO.Compression.ZipFile",
        "System.IO.FileSystem",
        "System.IO.MemoryMappedFiles",
        "System.Linq",
        "System.Linq.Expressions",
        "System.Linq.Queryable",
        "System.Memory",
        "System.Net.Http",
        "System.Net.Http.Json",
        "System.Net.Primitives",
        "System.Net.Sockets",
        "System.Net.WebSockets",
        "System.Numerics.Vectors",
        "System.ObjectModel",
        "System.Private.Uri",
        "System.Private.Xml",
        "System.Private.Xml.Linq",
        "System.Reflection",
        "System.Reflection.Emit",
        "System.Reflection.Emit.ILGeneration",
        "System.Reflection.Emit.Lightweight",
        "System.Reflection.Extensions",
        "System.Reflection.Metadata",
        "System.Reflection.Primitives",
        "System.Resources.ResourceManager",
        "System.Runtime.CompilerServices.Unsafe",
        "System.Runtime.Extensions",
        "System.Runtime.Handles",
        "System.Runtime.InteropServices",
        "System.Runtime.Intrinsics",
        "System.Runtime.Loader",
        "System.Runtime.Numerics",
        "System.Runtime.Serialization.Formatters",
        "System.Runtime.Serialization.Json",
        "System.Runtime.Serialization.Primitives",
        "System.Security.Claims",
        "System.Security.Cryptography",
        "System.Security.Principal",
        "System.Text.Encoding",
        "System.Text.Encoding.Extensions",
        "System.Text.Encodings.Web",
        "System.Text.Json",
        "System.Text.RegularExpressions",
        "System.Threading",
        "System.Threading.Channels",
        "System.Threading.Tasks",
        "System.Threading.Tasks.Extensions",
        "System.Threading.Tasks.Parallel",
        "System.Threading.Thread",
        "System.Threading.ThreadPool",
        "System.Threading.Timer",
        "System.ValueTuple",
        "System.Xml",
        "System.Xml.Linq",
        "System.Xml.ReaderWriter",
        "System.Xml.XDocument",
        "System.Xml.XmlDocument",
    ];

    public static DoctorReport Scan(string targetPath, string? spt5Dir = null, string? spt4Dir = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);

        // 1. Direct .dll file scan
        if (File.Exists(targetPath) && targetPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            return ScanCompiledAssembliesOnly([Path.GetFullPath(targetPath)], spt5Dir, spt4Dir, directoryScanRoot: null);
        }

        // 2. Project/solution manifest or directory containing manifests
        if (ProjectHealthAnalyzer.TryDiscoverProjects(targetPath, out var projects, out var workspaceBoundaryDir, out var projectError))
        {
            var projectReport = ProjectHealthAnalyzer.AnalyzeDiscoveredProjects(projects, workspaceBoundaryDir, spt5Dir);
            var combinedScanned = new List<string>(projectReport.ScannedAssemblies);
            var combinedDiagnostics = new List<DoctorDiagnostic>(projectReport.Diagnostics);

            var builtDlls = new List<string>();
            var builtDllByCsproj = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var seenDllPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var proj in projects)
            {
                if (proj.IsDedicatedServerMod || proj.IsTestOrBenchmarkProject || proj.IsStandaloneExecutableUtility || proj.SuppressesBuildOutput)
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
            }

            var capabilities = projectReport.Capabilities;
            var upstreamBaseline = projectReport.UpstreamBaseline;
            PatchResolutionSummary? patchSummary = null;
            var engineAPatchFindings = new HashSet<(string AssemblyName, string RuleId, string SourceType, string SourceMember)>();
            InteropUniverse? sharedUniverse = null;
            var unbuiltProjects = new List<ProjectHealthAnalyzer.DiscoveredProject>();

            foreach (var proj in projects)
            {
                if (proj.IsDedicatedServerMod || proj.IsTestOrBenchmarkProject || proj.IsStandaloneExecutableUtility || proj.SuppressesBuildOutput)
                {
                    continue;
                }

                if (!builtDllByCsproj.ContainsKey(proj.CsprojPath))
                {
                    unbuiltProjects.Add(proj);
                }
            }

            try
            {
                if (builtDlls.Count > 0)
                {
                    var extraDirs = CollectAssemblyDirectories(builtDlls);
                    sharedUniverse = InteropUniverse.Open(spt5Dir, extraDirs);

                    var patchReport = PatchSafetyAnalyzer.Analyze(builtDlls, sharedUniverse);
                    capabilities = patchReport.Capabilities;
                    upstreamBaseline = sharedUniverse.UpstreamBaseline ?? upstreamBaseline;
                    patchSummary = patchReport.PatchResolution;
                    AppendUniqueDiagnostics(combinedDiagnostics, patchReport.Diagnostics);

                    AppendUniqueDiagnostics(
                        combinedDiagnostics,
                        ScanProjectBinSiblingsForInteropShadows(projects, builtDllByCsproj, sharedUniverse));
                    AppendUniqueDiagnostics(
                        combinedDiagnostics,
                        ScanCompiledAssemblyRefInteropShadows(builtDlls, sharedUniverse));
                    AppendUniqueDiagnostics(
                        combinedDiagnostics,
                        ProjectHealthAnalyzer.ScanCompiledAssembliesForPrePatchVersionGate(builtDlls, spt5Dir));
                    AppendUniqueDiagnostics(
                        combinedDiagnostics,
                        ScanDuplicatePluginGuids(builtDlls, skippedCoreDlls: [], spt5Dir));

                    foreach (var d in patchReport.Diagnostics)
                    {
                        if (IsSharedPatchRuleId(d.RuleId) && !string.IsNullOrWhiteSpace(d.SourceType))
                        {
                            engineAPatchFindings.Add((
                                d.AssemblyName,
                                d.RuleId,
                                d.SourceType!,
                                NormalizeSharedPatchSourceMember(d.SourceMember)));
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(spt5Dir))
                    {
                        var diffReport = BinaryApiDiffer.Analyze(builtDlls, sharedUniverse);
                        AppendUniqueDiagnostics(combinedDiagnostics, diffReport.Diagnostics);
                    }

                    if (!string.IsNullOrWhiteSpace(spt4Dir))
                    {
                        SymbolAnchorMapper.EnrichDiagnostics(combinedDiagnostics, sharedUniverse, spt4Dir);
                    }
                }
                else if (!string.IsNullOrWhiteSpace(spt5Dir) && unbuiltProjects.Count > 0)
                {
                    // BL-114: Open InteropUniverse on unbuilt SPT 5.0 projects so Roslyn patch discovery runs .db / .pdata checks
                    sharedUniverse = InteropUniverse.Open(spt5Dir);
                    capabilities = sharedUniverse.Capabilities;
                    upstreamBaseline = sharedUniverse.UpstreamBaseline ?? upstreamBaseline;
                }

                // Engine B: In-memory Roslyn semantic analysis (SPTIL001-SPTIL037) + BL-114 unbuilt .db/.pdata patch discovery
                var roslynAnalyzedIl2CppDlls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var roslynAnalyzedTaskDlls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var roslynAnalyzedBepInExIl2CppDlls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var roslynRanIl2CppByCsproj = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var unbuiltPatchAccumulator = new UnbuiltPatchSummaryAccumulator();
                var suppressedInSourceCount = 0;
                var freshnessNotices = new List<string>();
                foreach (var proj in projects)
                {
                    if (proj.IsDedicatedServerMod || proj.IsTestOrBenchmarkProject || proj.IsStandaloneExecutableUtility || proj.SuppressesBuildOutput)
                    {
                        continue;
                    }

                    if (builtDllByCsproj.TryGetValue(proj.CsprojPath, out var staleCheckDll) &&
                        TryBuildStaleCompiledDllNotice(proj, staleCheckDll, workspaceBoundaryDir) is { } staleNotice)
                    {
                        freshnessNotices.Add(staleNotice);
                    }

                    var roslynDiagnostics = AnalyzeProjectWithRoslynInMemory(
                        proj,
                        workspaceBoundaryDir,
                        spt5Dir,
                        builtDllByCsproj,
                        engineAPatchFindings,
                        combinedDiagnostics,
                        sharedUniverse,
                        unbuiltPatchAccumulator,
                        out var roslynRanIl2Cpp,
                        out var roslynRanTask,
                        out var roslynRanBepInExIl2Cpp,
                        out var projectSuppressedCount);
                    suppressedInSourceCount += projectSuppressedCount;
                    if (roslynRanIl2Cpp)
                    {
                        roslynRanIl2CppByCsproj.Add(proj.CsprojPath);
                    }

                    if (builtDllByCsproj.TryGetValue(proj.CsprojPath, out var analyzedDll))
                    {
                        if (roslynRanIl2Cpp)
                        {
                            roslynAnalyzedIl2CppDlls.Add(analyzedDll);
                        }

                        if (roslynRanTask)
                        {
                            roslynAnalyzedTaskDlls.Add(analyzedDll);
                        }

                        if (roslynRanBepInExIl2Cpp)
                        {
                            roslynAnalyzedBepInExIl2CppDlls.Add(analyzedDll);
                        }
                    }

                    AppendUniqueDiagnostics(combinedDiagnostics, roslynDiagnostics);
                }

                // Emit honest UNBUILT_PROJECT_ASSEMBLY after Roslyn + InteropUniverse execution is known per project
                var universeHasNativeMaps = sharedUniverse is { Capabilities: { MethodAddressDbLoaded: true } } ||
                                            sharedUniverse is { Capabilities: { PdataLoaded: true } };
                foreach (var proj in unbuiltProjects)
                {
                    var projRanIl2CppRoslyn = roslynRanIl2CppByCsproj.Contains(proj.CsprojPath);
                    var unbuiltRanNativeMaps = projRanIl2CppRoslyn && universeHasNativeMaps;
                    var unbuiltMsg = unbuiltRanNativeMaps
                        ? $"No compiled output assembly '{proj.AssemblyName}.dll' was found on disk for '{proj.ProjectName}'; ran manifest, Roslyn source, and native .db/.pdata checks (compiled-IL, diff-api, and bin/-sibling shadow checks were skipped)."
                        : projRanIl2CppRoslyn
                            ? $"No compiled output assembly '{proj.AssemblyName}.dll' was found on disk for '{proj.ProjectName}'; ran manifest and in-memory C# source checks only."
                            : $"No compiled output assembly '{proj.AssemblyName}.dll' was found on disk for '{proj.ProjectName}'; ran manifest checks only (build or restore net10.0 IL2CPP references for C# source and native .db/.pdata checks).";
                    var unbuiltFix = unbuiltRanNativeMaps
                        ? $"Run 'dotnet build' on '{Path.GetFileName(proj.CsprojPath)}' (or pass the compiled .dll path directly if using a custom <BaseOutputPath> / <OutputPath>) to include compiled-IL, diff-api, and bin/-sibling shadow checks."
                        : $"Run 'dotnet build' on '{Path.GetFileName(proj.CsprojPath)}' (or pass --spt-dir / the compiled .dll path directly if using a custom <BaseOutputPath> / <OutputPath>) to include native .db/.pdata, compiled-IL, diff-api, and bin/-sibling shadow checks.";

                    combinedDiagnostics.Add(new DoctorDiagnostic(
                        RuleId: RuleIds.UnbuiltProjectAssembly,
                        Severity: DoctorSeverity.Info,
                        Certainty: DiagnosticCertainty.ManualCheck,
                        Message: unbuiltMsg,
                        RecommendedFix: unbuiltFix,
                        AssemblyName: proj.ProjectName,
                        AssemblyPath: null,
                        SourceType: null,
                        SourceMember: null,
                        TargetAssembly: null,
                        TargetType: null,
                        TargetMember: null,
                        FilePath: proj.CsprojPath));
                }

                patchSummary = unbuiltPatchAccumulator.MergeWith(patchSummary);

                // Engine A compiled-IL trap parity (SPTIL003, SPTIL023, SPTIL024, SPTIL026-SPTIL034): run only on built DLLs where Roslyn Engine B did not cover that rule
                var dllsNeedingCompiledTraps = builtDlls
                    .Where(dll => !roslynAnalyzedIl2CppDlls.Contains(dll) ||
                                  !roslynAnalyzedTaskDlls.Contains(dll) ||
                                  !roslynAnalyzedBepInExIl2CppDlls.Contains(dll))
                    .ToArray();
                if (dllsNeedingCompiledTraps.Length > 0)
                {
                    var compiledTrapDiagnostics = CompiledIlTrapAnalyzer.Analyze(dllsNeedingCompiledTraps, sharedUniverse);
                    var filteredCompiledTraps = compiledTrapDiagnostics
                        .Where(d =>
                        {
                            if (string.IsNullOrWhiteSpace(d.AssemblyPath))
                            {
                                return true;
                            }

                            var fullDll = Path.GetFullPath(d.AssemblyPath);
                            if (string.Equals(d.RuleId, RuleIds.Sptil023BareAwaitOnIl2CppTask, StringComparison.Ordinal))
                            {
                                return !roslynAnalyzedTaskDlls.Contains(fullDll);
                            }

                            if (string.Equals(d.RuleId, RuleIds.Sptil003BepInDependencyRangeOrLegacyGuid, StringComparison.Ordinal))
                            {
                                return !roslynAnalyzedBepInExIl2CppDlls.Contains(fullDll);
                            }

                            return !roslynAnalyzedIl2CppDlls.Contains(fullDll);
                        })
                        .ToList();
                    AppendUniqueDiagnostics(combinedDiagnostics, filteredCompiledTraps);
                }

                return new DoctorReport(
                    Command: "scan",
                    ScannedAssemblies: combinedScanned,
                    Capabilities: capabilities,
                    PatchResolution: patchSummary,
                    Diagnostics: combinedDiagnostics,
                    UpstreamBaseline: upstreamBaseline,
                    SuppressedInSourceCount: suppressedInSourceCount,
                    Spt4EnrichmentActive: !string.IsNullOrWhiteSpace(spt4Dir),
                    FreshnessNotices: freshnessNotices);
            }
            finally
            {
                sharedUniverse?.Dispose();
            }
        }

        // 3. Directory containing only compiled .dll assemblies (e.g. BepInEx/plugins or BepInEx/plugins/mymod)
        if (Directory.Exists(targetPath))
        {
            var fullDir = Path.GetFullPath(targetPath);
            var (allDlls, skippedCoreDlls, skippedCoreDir) = EnumerateDeployedDirectoryDllsPartitioned(fullDir);
            var managedDlls = allDlls
                .Where(HasEcma335Metadata)
                .ToArray();
            var managedSkippedCoreDlls = skippedCoreDlls
                .Where(HasEcma335Metadata)
                .ToArray();

            if (allDlls.Length > 0)
            {
                if (managedDlls.Length == 0)
                {
                    throw new IOException(
                        $"Directory '{targetPath}' contains {allDlls.Length} native/non-ECMA-335 or corrupt .dll file(s) and zero managed .NET assemblies to scan.");
                }

                return ScanCompiledAssembliesOnly(
                    managedDlls,
                    spt5Dir,
                    spt4Dir,
                    directoryScanRoot: fullDir,
                    skippedCoreDlls: managedSkippedCoreDlls,
                    skippedCoreDirectory: skippedCoreDir);
            }

            if (managedSkippedCoreDlls.Length > 0 && skippedCoreDir is not null)
            {
                using var coreOnlyUniverse = InteropUniverse.Open(spt5Dir);
                return new DoctorReport(
                    Command: "scan",
                    ScannedAssemblies: [],
                    Capabilities: coreOnlyUniverse.Capabilities,
                    PatchResolution: null,
                    Diagnostics: [],
                    UpstreamBaseline: coreOnlyUniverse.UpstreamBaseline,
                    Spt4EnrichmentActive: !string.IsNullOrWhiteSpace(spt4Dir),
                    FreshnessNotices:
                    [
                        BuildSkippedCoreDirectoryNotice(skippedCoreDir, managedSkippedCoreDlls.Length),
                    ]);
            }

            if (!string.IsNullOrWhiteSpace(projectError) &&
                projectError.Contains("malformed .csproj", StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException(projectError);
            }

            throw new IOException($"Directory '{targetPath}' contains zero .sln, .slnx, .csproj, or .dll files to scan.");
        }

        throw new IOException(projectError ?? $"Target path '{targetPath}' could not be resolved as a .sln, .slnx, .csproj, .dll, or directory.");
    }

    public static bool HasEcma335Metadata(string dllPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dllPath);
        try
        {
            using var fs = new FileStream(dllPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var fileLength = fs.Length;
            if (fileLength < 64)
            {
                return false;
            }

            using var peReader = new PEReader(fs);
            if (!peReader.HasMetadata || peReader.PEHeaders.CorHeader is not { } corHeader)
            {
                return false;
            }

            foreach (var section in peReader.PEHeaders.SectionHeaders)
            {
                if (section.SizeOfRawData > 0 &&
                    (section.PointerToRawData < 0 || (long)section.PointerToRawData + section.SizeOfRawData > fileLength))
                {
                    return false;
                }
            }

            var metaDir = corHeader.MetadataDirectory;
            if (metaDir.Size <= 0 ||
                !peReader.PEHeaders.TryGetDirectoryOffset(metaDir, out var metaOffset) ||
                metaOffset < 0 ||
                (long)metaOffset + metaDir.Size > fileLength)
            {
                return false;
            }

            var mr = peReader.GetMetadataReader();
            if (mr.IsAssembly)
            {
                _ = mr.GetString(mr.GetAssemblyDefinition().Name);
            }

            return true;
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }

    private static DoctorReport ScanCompiledAssembliesOnly(
        IReadOnlyList<string> dllPaths,
        string? spt5Dir,
        string? spt4Dir,
        string? directoryScanRoot,
        string[]? skippedCoreDlls = null,
        string? skippedCoreDirectory = null)
    {
        var extraDirs = CollectAssemblyDirectories(dllPaths);
        using var sharedUniverse = InteropUniverse.Open(spt5Dir, extraDirs);

        var patchReport = PatchSafetyAnalyzer.Analyze(dllPaths, sharedUniverse);
        var diagnostics = new List<DoctorDiagnostic>(patchReport.Diagnostics);

        var compiledTrapDiagnostics = CompiledIlTrapAnalyzer.Analyze(dllPaths, sharedUniverse);
        AppendUniqueDiagnostics(diagnostics, compiledTrapDiagnostics);

        AppendUniqueDiagnostics(
            diagnostics,
            ScanDirectoryForInteropShadows(directoryScanRoot, dllPaths, sharedUniverse));
        AppendUniqueDiagnostics(
            diagnostics,
            ScanCompiledAssemblyRefInteropShadows(dllPaths, sharedUniverse));
        AppendUniqueDiagnostics(
            diagnostics,
            ProjectHealthAnalyzer.ScanCompiledAssembliesForPrePatchVersionGate(dllPaths, spt5Dir));
        AppendUniqueDiagnostics(
            diagnostics,
            ScanDuplicatePluginGuids(dllPaths, skippedCoreDlls ?? [], spt5Dir));

        if (!string.IsNullOrWhiteSpace(spt5Dir))
        {
            var diffReport = BinaryApiDiffer.Analyze(dllPaths, sharedUniverse);
            AppendUniqueDiagnostics(diagnostics, diffReport.Diagnostics);
        }

        if (!string.IsNullOrWhiteSpace(spt4Dir))
        {
            SymbolAnchorMapper.EnrichDiagnostics(diagnostics, sharedUniverse, spt4Dir);
        }

        var notices = skippedCoreDirectory is not null && skippedCoreDlls is { Length: > 0 }
            ? new[] { BuildSkippedCoreDirectoryNotice(skippedCoreDirectory, skippedCoreDlls.Length) }
            : [];

        return new DoctorReport(
            Command: "scan",
            ScannedAssemblies: dllPaths,
            Capabilities: patchReport.Capabilities,
            PatchResolution: patchReport.PatchResolution,
            Diagnostics: diagnostics,
            UpstreamBaseline: sharedUniverse.UpstreamBaseline,
            Spt4EnrichmentActive: !string.IsNullOrWhiteSpace(spt4Dir),
            FreshnessNotices: notices);
    }

    private static string BuildSkippedCoreDirectoryNotice(string skippedCoreDirectory, int coreDllCount) =>
        $"Skipped core directory '{skippedCoreDirectory}' ({coreDllCount.ToString(CultureInfo.InvariantCulture)} core DLL(s)); pass that folder directly to scan SPTushonka core modules.";

    public static string[] EnumerateDeployedDirectoryDlls(string rootDir) =>
        EnumerateDeployedDirectoryDllsPartitioned(rootDir, skipSptushonkaCoreSubdir: true).ModDlls;

    public static (string[] ModDlls, string[] SkippedCoreDlls, string? SkippedCoreDirectory) EnumerateDeployedDirectoryDllsPartitioned(
        string rootDir,
        bool skipSptushonkaCoreSubdir = true)
    {
        var modResults = new List<string>();
        var coreResults = new List<string>();
        string? skippedCoreDir = null;
        var visitedDirs = new HashSet<string>(ProjectHealthAnalyzer.FileSystemPathComparer);
        var stack = new Stack<(string Dir, bool InSkippedCore)>();
        var fullRoot = Path.GetFullPath(rootDir);
        visitedDirs.Add(ProjectHealthAnalyzer.TryCanonicalizeDirectoryForCycleGuard(fullRoot));
        stack.Push((fullRoot, false));

        while (stack.Count > 0)
        {
            var (dir, inSkippedCore) = stack.Pop();
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(dir, "*.dll", SearchOption.TopDirectoryOnly);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            var targetList = inSkippedCore ? coreResults : modResults;
            foreach (var file in files)
            {
                targetList.Add(Path.GetFullPath(file));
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
                if (name.Equals(".git", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!visitedDirs.Add(ProjectHealthAnalyzer.TryCanonicalizeDirectoryForCycleGuard(sub)))
                {
                    continue;
                }

                // Skip sptushonka/ strictly when it is a subdirectory of a broader scan (never when explicitly targeted as rootDir)
                var isCoreSubdir = inSkippedCore ||
                                   (skipSptushonkaCoreSubdir &&
                                    name.Equals("sptushonka", StringComparison.OrdinalIgnoreCase));
                if (isCoreSubdir && !inSkippedCore && skippedCoreDir is null)
                {
                    skippedCoreDir = Path.GetFullPath(sub);
                }

                stack.Push((sub, isCoreSubdir));
            }
        }

        modResults.Sort(StringComparer.OrdinalIgnoreCase);
        coreResults.Sort(StringComparer.OrdinalIgnoreCase);
        return ([.. modResults], [.. coreResults], skippedCoreDir);
    }

    private sealed record DiscoveredPluginGuid(
        string Guid,
        string TypeFullName,
        string AssemblyName,
        string AssemblyPath,
        bool IsCorePlugin);

    private static List<DoctorDiagnostic> ScanDuplicatePluginGuids(
        IReadOnlyList<string> scannedDlls,
        string[] skippedCoreDlls,
        string? spt5Dir)
    {
        if (scannedDlls.Count == 0)
        {
            return [];
        }

        var entries = new List<DiscoveredPluginGuid>();
        var seenPaths = new HashSet<string>(ProjectHealthAnalyzer.FileSystemPathComparer);
        var scannedAssemblyNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var dll in scannedDlls)
        {
            var full = Path.GetFullPath(dll);
            if (seenPaths.Add(full))
            {
                var beforeCount = entries.Count;
                CollectPluginGuidsFromAssembly(full, isCorePlugin: false, entries);
                for (var i = beforeCount; i < entries.Count; i++)
                {
                    scannedAssemblyNames.Add(entries[i].AssemblyName);
                }

                var stem = Path.GetFileNameWithoutExtension(full);
                if (!string.IsNullOrWhiteSpace(stem))
                {
                    scannedAssemblyNames.Add(stem);
                }
            }
        }

        foreach (var coreDll in skippedCoreDlls)
        {
            var full = Path.GetFullPath(coreDll);
            if (seenPaths.Add(full))
            {
                CollectPluginGuidsFromAssembly(full, isCorePlugin: true, entries);
            }
        }

        if (skippedCoreDlls.Length == 0 && !string.IsNullOrWhiteSpace(spt5Dir))
        {
            foreach (var coreDir in ProbeSpt5CorePluginDirectories(spt5Dir))
            {
                IEnumerable<string> coreFiles;
                try
                {
                    coreFiles = Directory.EnumerateFiles(coreDir, "*.dll", SearchOption.AllDirectories);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                foreach (var coreDll in coreFiles)
                {
                    var full = Path.GetFullPath(coreDll);
                    var coreStem = Path.GetFileNameWithoutExtension(full);
                    if (!string.IsNullOrWhiteSpace(coreStem) && scannedAssemblyNames.Contains(coreStem))
                    {
                        continue;
                    }

                    if (seenPaths.Add(full) && HasEcma335Metadata(full))
                    {
                        CollectPluginGuidsFromAssembly(full, isCorePlugin: true, entries);
                    }
                }
            }
        }

        if (entries.Count < 2)
        {
            return [];
        }

        var diagnostics = new List<DoctorDiagnostic>();
        foreach (var group in entries
            .GroupBy(static e => e.Guid, StringComparer.OrdinalIgnoreCase)
            .OrderBy(static g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var members = group
                .OrderBy(static e => e.IsCorePlugin ? 1 : 0)
                .ThenBy(static e => e.AssemblyPath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(static e => e.TypeFullName, StringComparer.Ordinal)
                .ToList();
            if (members.Count < 2)
            {
                continue;
            }

            foreach (var member in members)
            {
                if (member.IsCorePlugin)
                {
                    continue;
                }

                var others = members.Where(other => !ReferenceEquals(other, member)).ToList();
                var coreCollision = others.FirstOrDefault(static o => o.IsCorePlugin);
                string message;
                if (coreCollision is not null)
                {
                    var coreFile = Path.GetFileName(coreCollision.AssemblyPath);
                    message =
                        $"Plugin type '{member.TypeFullName}' declares [BepInPlugin] GUID '{member.Guid}', which collides with core SPT plugin '{coreCollision.TypeFullName}' in '{coreFile}'.";
                }
                else
                {
                    var firstOther = others[0];
                    var otherFile = Path.GetFileName(firstOther.AssemblyPath);
                    var extraCount = others.Count - 1;
                    var extraSuffix = extraCount > 0
                        ? $" and {extraCount.ToString(CultureInfo.InvariantCulture)} other plugin(s)"
                        : string.Empty;
                    message =
                        $"Plugin type '{member.TypeFullName}' declares duplicate [BepInPlugin] GUID '{member.Guid}' (also declared by '{firstOther.TypeFullName}' in '{otherFile}'{extraSuffix}).";
                }

                diagnostics.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.DuplicatePluginGuid,
                    Severity: DoctorSeverity.Error,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: message,
                    RecommendedFix: "Remove the duplicate mod copy or assign a unique reverse-DNS [BepInPlugin] GUID that does not collide with another plugin or com.sptushonka.* core module.",
                    AssemblyName: member.AssemblyName,
                    AssemblyPath: member.AssemblyPath,
                    SourceType: member.TypeFullName,
                    SourceMember: null,
                    TargetAssembly: null,
                    TargetType: null,
                    TargetMember: null,
                    Category: "Manifest"));
            }
        }

        return diagnostics;
    }

    private static IEnumerable<string> ProbeSpt5CorePluginDirectories(string spt5Dir)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(spt5Dir.Trim()));
        var direct = Path.Combine(full, "BepInEx", "plugins", "sptushonka");
        if (Directory.Exists(direct))
        {
            yield return direct;
            yield break;
        }

        var leaf = Path.GetFileName(full);
        if (string.Equals(leaf, "BepInEx", StringComparison.OrdinalIgnoreCase))
        {
            var underBepInEx = Path.Combine(full, "plugins", "sptushonka");
            if (Directory.Exists(underBepInEx))
            {
                yield return underBepInEx;
                yield break;
            }
        }

        if (string.Equals(leaf, "interop", StringComparison.OrdinalIgnoreCase))
        {
            var parentBepInEx = Path.GetDirectoryName(full);
            if (!string.IsNullOrWhiteSpace(parentBepInEx))
            {
                var siblingCore = Path.Combine(parentBepInEx, "plugins", "sptushonka");
                if (Directory.Exists(siblingCore))
                {
                    yield return siblingCore;
                }
            }
        }
    }

    private static void CollectPluginGuidsFromAssembly(
        string fullPath,
        bool isCorePlugin,
        List<DiscoveredPluginGuid> entries)
    {
        try
        {
            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var peReader = new PEReader(fs);
            if (!peReader.HasMetadata)
            {
                return;
            }

            var mr = peReader.GetMetadataReader();
            var asmName = mr.IsAssembly
                ? MethodAddressDb.NormalizeShortAssemblyName(mr.GetString(mr.GetAssemblyDefinition().Name))
                : Path.GetFileNameWithoutExtension(fullPath);

            foreach (var tdHandle in mr.TypeDefinitions)
            {
                var td = mr.GetTypeDefinition(tdHandle);
                if ((td.Attributes & TypeAttributes.Abstract) != 0)
                {
                    continue;
                }

                foreach (var caHandle in td.GetCustomAttributes())
                {
                    var ca = mr.GetCustomAttribute(caHandle);
                    if (!CompiledIlTrapAnalyzer.IsExactCustomAttributeType(mr, ca.Constructor, "BepInEx", "BepInPlugin") || ca.Value.IsNil)
                    {
                        continue;
                    }

                    string? rawGuid;
                    try
                    {
                        var blob = mr.GetBlobReader(ca.Value);
                        if (blob.RemainingBytes < 2 || blob.ReadUInt16() != 0x0001)
                        {
                            continue;
                        }

                        rawGuid = blob.ReadSerializedString();
                    }
                    catch (BadImageFormatException)
                    {
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(rawGuid))
                    {
                        continue;
                    }

                    var typeName = MetadataNameHelper.GetTypeDefinitionFullName(mr, tdHandle);
                    entries.Add(new DiscoveredPluginGuid(
                        rawGuid.Trim(),
                        typeName,
                        asmName,
                        fullPath,
                        isCorePlugin));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
        }
    }

    private static List<DoctorDiagnostic> ScanDirectoryForInteropShadows(
        string? directoryRoot,
        IReadOnlyList<string> scannedDlls,
        InteropUniverse universe)
    {
        var candidates = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var dll in scannedDlls)
        {
            var full = Path.GetFullPath(dll);
            if (seen.Add(full))
            {
                candidates.Add(full);
            }
        }

        if (!string.IsNullOrWhiteSpace(directoryRoot) && Directory.Exists(directoryRoot))
        {
            foreach (var dll in EnumerateDeployedDirectoryDlls(directoryRoot))
            {
                if (seen.Add(dll))
                {
                    candidates.Add(dll);
                }
            }
        }

        var hasInteropMap = universe.InteropAssemblyShortNames.Count > 0;
        var hasAnyIl2CppAssembly = hasInteropMap || candidates.Any(ReferencesIl2CppHostOrRuntime);
        if (!hasAnyIl2CppAssembly)
        {
            return [];
        }

        var diagnostics = new List<DoctorDiagnostic>();
        foreach (var dllPath in candidates)
        {
            var fileStem = Path.GetFileNameWithoutExtension(dllPath);
            if (string.IsNullOrWhiteSpace(fileStem))
            {
                continue;
            }

            string? interopPath = null;
            var collidesWithInterop = hasInteropMap
                ? universe.TryGetInteropAssemblyPath(fileStem, out interopPath)
                : ProjectHealthAnalyzer.IsKnownDegradedInteropCollisionName(fileStem);

            if (!collidesWithInterop)
            {
                continue;
            }

            if (interopPath is not null &&
                string.Equals(Path.GetFullPath(dllPath), Path.GetFullPath(interopPath), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!TryReadEcma335AssemblyIdentity(dllPath, out var identity))
            {
                continue;
            }

            var fileName = Path.GetFileName(dllPath);
            if (identity.IsIl2CppInteropAssembly)
            {
                diagnostics.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.InteropAssemblyShadow,
                    Severity: DoctorSeverity.Warning,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: $"Redistributed IL2CPP interop copy '{fileName}' duplicates 'BepInEx/interop/{fileName}', risking version drift across EFT/SPT updates and triggering BepInXDX 'Ignored ...' notices.",
                    RecommendedFix: $"Remove '{fileName}' from the plugin folder and set <Private>false</Private> (or ExcludeAssets=\"runtime\") on game/interop references so BepInXDX loads 'BepInEx/interop/{fileName}'.",
                    AssemblyName: fileStem,
                    AssemblyPath: dllPath,
                    SourceType: null,
                    SourceMember: null,
                    TargetAssembly: fileStem,
                    TargetType: null,
                    TargetMember: null,
                    Category: "Manifest"));
            }
            else
            {
                diagnostics.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.InteropAssemblyShadow,
                    Severity: DoctorSeverity.Error,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: $"Managed assembly '{fileName}' collides with 'BepInEx/interop/{fileName}'. In BepInXDX <= be.102, plugin DLLs load before BepInEx/interop and crash other mods; in >= be.103, BepInXDX ignores the plugin copy and forces this mod onto incompatible IL2CPP wrappers.",
                    RecommendedFix: $"Remove '{fileName}' from BepInEx/plugins/ (use System.Text.Json or EFT's native Il2Cpp wrapper instead, or internalize with ILRepack / load a renamed payload via a custom AssemblyLoadContext).",
                    AssemblyName: fileStem,
                    AssemblyPath: dllPath,
                    SourceType: null,
                    SourceMember: null,
                    TargetAssembly: fileStem,
                    TargetType: null,
                    TargetMember: null,
                    Category: "Manifest"));
            }
        }

        return diagnostics;
    }

    private static List<DoctorDiagnostic> ScanProjectBinSiblingsForInteropShadows(
        IReadOnlyList<ProjectHealthAnalyzer.DiscoveredProject> projects,
        Dictionary<string, string> builtDllByCsproj,
        InteropUniverse universe)
    {
        var diagnostics = new List<DoctorDiagnostic>();
        var checkedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hasInteropMap = universe.InteropAssemblyShortNames.Count > 0;

        foreach (var proj in projects)
        {
            if (!proj.IsNet10ClientProject ||
                !builtDllByCsproj.TryGetValue(proj.CsprojPath, out var builtDll))
            {
                continue;
            }

            var binDir = Path.GetDirectoryName(builtDll);
            if (string.IsNullOrWhiteSpace(binDir) || !Directory.Exists(binDir) || !checkedDirs.Add(binDir))
            {
                continue;
            }

            foreach (var siblingPath in Directory.EnumerateFiles(binDir, "*.dll", SearchOption.TopDirectoryOnly)
                         .Select(Path.GetFullPath)
                         .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase))
            {
                var fileStem = Path.GetFileNameWithoutExtension(siblingPath);
                if (string.IsNullOrWhiteSpace(fileStem))
                {
                    continue;
                }

                string? interopPath = null;
                var collidesWithInterop = hasInteropMap
                    ? universe.TryGetInteropAssemblyPath(fileStem, out interopPath)
                    : ProjectHealthAnalyzer.IsKnownDegradedInteropCollisionName(fileStem);

                if (!collidesWithInterop)
                {
                    continue;
                }

                if (interopPath is not null &&
                    string.Equals(siblingPath, Path.GetFullPath(interopPath), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!TryReadEcma335AssemblyIdentity(siblingPath, out var identity) ||
                    identity.IsIl2CppInteropAssembly)
                {
                    // Skip IsIl2CppInteropAssembly copies in bin/ (e.g., <Reference Include="Newtonsoft.Json" /> without Private=false).
                    continue;
                }

                var fileName = Path.GetFileName(siblingPath);
                diagnostics.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.InteropAssemblyShadow,
                    Severity: DoctorSeverity.Error,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: $"Build output directory for '{proj.ProjectName}' contains managed '{fileName}', which collides with 'BepInEx/interop/{fileName}'. Shipping it into BepInEx/plugins/ breaks either other mods (<= be.102) or this mod (>= be.103).",
                    RecommendedFix: $"Remove the managed '{fileStem}' NuGet/copy reference so '{fileName}' is not emitted to bin/, or internalize with ILRepack / load a renamed payload via AssemblyLoadContext.",
                    AssemblyName: proj.AssemblyName,
                    AssemblyPath: siblingPath,
                    SourceType: null,
                    SourceMember: null,
                    TargetAssembly: fileStem,
                    TargetType: null,
                    TargetMember: null,
                    Category: "Manifest"));
            }
        }

        return diagnostics;
    }

    private static List<DoctorDiagnostic> ScanCompiledAssemblyRefInteropShadows(
        IReadOnlyList<string> dllPaths,
        InteropUniverse universe)
    {
        var diagnostics = new List<DoctorDiagnostic>();
        var hasInteropMap = universe.InteropAssemblyShortNames.Count > 0;
        var interopPublicKeyCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var dllPath in dllPaths)
        {
            var fullPath = Path.GetFullPath(dllPath);
            var fileStem = Path.GetFileNameWithoutExtension(fullPath);
            if (hasInteropMap &&
                universe.TryGetInteropAssemblyPath(fileStem, out var selfInteropPath) &&
                string.Equals(fullPath, Path.GetFullPath(selfInteropPath), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                using var stream = File.OpenRead(fullPath);
                using var peReader = new PEReader(stream);
                if (!peReader.HasMetadata)
                {
                    continue;
                }

                var mr = peReader.GetMetadataReader();
                var modAsmName = mr.IsAssembly
                    ? mr.GetString(mr.GetAssemblyDefinition().Name)
                    : fileStem;

                // Gate strictly to compiled IL2CPP assemblies so legacy SPT 4.1 Mono DLLs produce 0 FPs.
                var referencesIl2Cpp = false;
                var strongNamedRefs = new List<(string Name, string TokenHex)>();

                foreach (var asmRefHandle in mr.AssemblyReferences)
                {
                    var asmRef = mr.GetAssemblyReference(asmRefHandle);
                    var refName = mr.GetString(asmRef.Name);
                    if (refName.Equals("BepInEx.Unity.IL2CPP", StringComparison.OrdinalIgnoreCase) ||
                        refName.Equals("Il2CppInterop.Runtime", StringComparison.OrdinalIgnoreCase))
                    {
                        referencesIl2Cpp = true;
                    }

                    var pktBytes = mr.GetBlobBytes(asmRef.PublicKeyOrToken);
                    if (pktBytes.Length > 0)
                    {
                        strongNamedRefs.Add((refName, Convert.ToHexString(pktBytes).ToLowerInvariant()));
                    }
                }

                if (!referencesIl2Cpp || strongNamedRefs.Count == 0)
                {
                    continue;
                }

                var reportedRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (refName, tokenHex) in strongNamedRefs)
                {
                    if (!reportedRefs.Add(refName))
                    {
                        continue;
                    }

                    bool isMismatched;
                    if (hasInteropMap)
                    {
                        if (!universe.TryGetInteropAssemblyPath(refName, out var interopPath))
                        {
                            continue;
                        }

                        if (!interopPublicKeyCache.TryGetValue(interopPath, out var interopPubKeyHex))
                        {
                            interopPubKeyHex = TryReadEcma335AssemblyIdentity(interopPath, out var interopId)
                                ? interopId.PublicKeyHex
                                : string.Empty;
                            interopPublicKeyCache[interopPath] = interopPubKeyHex;
                        }

                        // Interop DLLs generated by Il2CppInterop.Generator are unsigned (empty PublicKey).
                        isMismatched = string.IsNullOrEmpty(interopPubKeyHex);
                    }
                    else
                    {
                        isMismatched = ProjectHealthAnalyzer.IsKnownDegradedInteropCollisionName(refName);
                    }

                    if (!isMismatched)
                    {
                        continue;
                    }

                    diagnostics.Add(new DoctorDiagnostic(
                        RuleId: RuleIds.InteropAssemblyShadow,
                        Severity: DoctorSeverity.Error,
                        Certainty: DiagnosticCertainty.ConfirmedTrap,
                        Message: $"Compiled IL2CPP assembly '{modAsmName}' references strong-named '{refName}' (PublicKeyToken={tokenHex}), which mismatches unsigned 'BepInEx/interop/{refName}.dll'. Under BepInXDX >= be.103, the runtime resolves the unsigned interop wrapper first and breaks managed calls.",
                        RecommendedFix: $"Stop referencing strong-named managed '{refName}' from the IL2CPP plugin: use System.Text.Json or EFT's unsigned Il2Cpp wrapper from EscapeFromTushonka.GameLibs, or internalize the managed dependency via ILRepack / a custom AssemblyLoadContext.",
                        AssemblyName: modAsmName,
                        AssemblyPath: fullPath,
                        SourceType: null,
                        SourceMember: null,
                        TargetAssembly: refName,
                        TargetType: null,
                        TargetMember: null,
                        Category: "Manifest"));
                }
            }
            catch (Exception ex) when (ex is IOException or BadImageFormatException or UnauthorizedAccessException)
            {
                // Ignore unreadable PE files here
            }
        }

        return diagnostics;
    }

    private static bool ReferencesIl2CppHostOrRuntime(string dllPath)
    {
        try
        {
            using var stream = File.OpenRead(dllPath);
            using var peReader = new PEReader(stream);
            if (!peReader.HasMetadata)
            {
                return false;
            }

            var mr = peReader.GetMetadataReader();
            foreach (var asmRefHandle in mr.AssemblyReferences)
            {
                var refName = mr.GetString(mr.GetAssemblyReference(asmRefHandle).Name);
                if (refName.Equals("BepInEx.Unity.IL2CPP", StringComparison.OrdinalIgnoreCase) ||
                    refName.Equals("Il2CppInterop.Runtime", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string[] CollectAssemblyDirectories(IReadOnlyList<string> assemblyPaths) =>
        assemblyPaths
            .Select(Path.GetDirectoryName)
            .Where(static d => !string.IsNullOrWhiteSpace(d))
            .Select(static d => d!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static List<DoctorDiagnostic> AnalyzeProjectWithRoslynInMemory(
        ProjectHealthAnalyzer.DiscoveredProject project,
        string workspaceBoundaryDir,
        string? spt5Dir,
        Dictionary<string, string> builtDllByCsproj,
        HashSet<(string AssemblyName, string RuleId, string SourceType, string SourceMember)> engineAPatchFindings,
        List<DoctorDiagnostic> existingDiagnostics,
        InteropUniverse? sharedUniverse,
        UnbuiltPatchSummaryAccumulator unbuiltPatchAccumulator,
        out bool roslynRanIl2Cpp,
        out bool roslynRanTask,
        out bool roslynRanBepInExIl2Cpp,
        out int suppressedInSourceCount)
    {
        roslynRanIl2Cpp = false;
        roslynRanTask = false;
        roslynRanBepInExIl2Cpp = false;
        suppressedInSourceCount = 0;
        List<(string Path, XDocument Doc)> xmlChain;
        try
        {
            xmlChain = ProjectHealthAnalyzer.LoadProjectXmlChain(project.CsprojPath, workspaceBoundaryDir);
        }
        catch (Exception ex) when (ex is IOException or XmlException)
        {
            return [];
        }

        var branchCtx = ProjectHealthAnalyzer.BuildActiveBranchContext(xmlChain);
        var msbuildProps = branchCtx.Properties;
        var conditionEvalProps = branchCtx.ConditionEvalProperties;
        var customItems = ProjectHealthAnalyzer.CollectSimpleMsBuildItems(xmlChain, msbuildProps, conditionEvalProps);
        var tfms = new List<string>();
        var packageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var assemblyRefNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hintPaths = new List<string>();
        var projectRefPaths = new List<string>();
        var compileDirectives = new List<(string? RawInclude, string? RawExclude, string? RawRemove, string XmlDirectory)>();
        var unconditionalDefines = new List<string> { "TRACE", "RELEASE" };
        var enableDefaultCompileItems = true;
        var implicitUsingsEnabled = false;
        var removedGlobalUsings = new HashSet<string>(StringComparer.Ordinal);
        var extraGlobalUsings = new List<(string NamespaceOrType, bool IsStatic, string? Alias)>();

        foreach (var (xmlPath, doc) in xmlChain)
        {
            var xmlDir = Path.GetDirectoryName(xmlPath)!;
            foreach (var el in doc.Descendants())
            {
                if (ProjectHealthAnalyzer.IsInsideMsBuildTarget(el))
                {
                    continue;
                }

                var local = el.Name.LocalName;
                var isTfmElement = local.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase) ||
                                   local.Equals("TargetFrameworks", StringComparison.OrdinalIgnoreCase);
                if (ProjectHealthAnalyzer.EvaluateElementConditionChain(el, conditionEvalProps, excludeTargetFrameworkProperty: isTfmElement) ==
                    ProjectHealthAnalyzer.MsBuildConditionResult.False)
                {
                    continue;
                }

                if (isTfmElement)
                {
                    var expanded = ProjectHealthAnalyzer.ExpandSimpleProperties(el.Value, msbuildProps);
                    var resolvedPieces = expanded
                        .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Where(static piece => !piece.Contains("$(", StringComparison.Ordinal))
                        .ToArray();
                    if (resolvedPieces.Length > 0 && !ProjectHealthAnalyzer.HasMsBuildCondition(el))
                    {
                        tfms.Clear();
                    }

                    foreach (var piece in resolvedPieces)
                    {
                        tfms.Add(piece);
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
                else if (local.Equals("ImplicitUsings", StringComparison.OrdinalIgnoreCase))
                {
                    var val = ProjectHealthAnalyzer.ExpandSimpleProperties(el.Value.Trim(), msbuildProps);
                    implicitUsingsEnabled =
                        val.Equals("enable", StringComparison.OrdinalIgnoreCase) ||
                        val.Equals("true", StringComparison.OrdinalIgnoreCase);
                }
                else if (local.Equals("Using", StringComparison.OrdinalIgnoreCase))
                {
                    var rem = ProjectHealthAnalyzer.GetAttributeOrdinalIgnoreCase(el, "Remove");
                    if (!string.IsNullOrWhiteSpace(rem))
                    {
                        foreach (var piece in ProjectHealthAnalyzer.ExpandSimpleProperties(rem, msbuildProps)
                                     .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            removedGlobalUsings.Add(piece);
                        }
                    }

                    var inc = ProjectHealthAnalyzer.GetAttributeOrdinalIgnoreCase(el, "Include");
                    if (!string.IsNullOrWhiteSpace(inc))
                    {
                        var isStatic = string.Equals(
                            ProjectHealthAnalyzer.GetAttributeOrdinalIgnoreCase(el, "Static")?.Trim(),
                            "true",
                            StringComparison.OrdinalIgnoreCase);
                        var alias = ProjectHealthAnalyzer.GetAttributeOrdinalIgnoreCase(el, "Alias")?.Trim();
                        foreach (var piece in ProjectHealthAnalyzer.ExpandSimpleProperties(inc, msbuildProps)
                                     .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            if (!piece.Contains("$(", StringComparison.Ordinal))
                            {
                                extraGlobalUsings.Add((piece, isStatic, string.IsNullOrWhiteSpace(alias) ? null : alias));
                            }
                        }
                    }
                }
                else if (local.Equals("DefineConstants", StringComparison.OrdinalIgnoreCase) &&
                         ProjectHealthAnalyzer.EvaluateElementConditionChain(el, conditionEvalProps) ==
                         ProjectHealthAnalyzer.MsBuildConditionResult.True)
                {
                    ProjectHealthAnalyzer.AppendUnconditionalDefineConstants(el.Value, msbuildProps, unconditionalDefines);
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
                    foreach (var expandedAsm in ProjectHealthAnalyzer.ExpandReferenceIncludeNames(inc, customItems, msbuildProps))
                    {
                        assemblyRefNames.Add(expandedAsm);
                    }

                    if (!string.IsNullOrWhiteSpace(inc))
                    {
                        foreach (var incToken in inc.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            if (incToken.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                            {
                                var resolvedDirectDll = TryResolveManifestPath(incToken, xmlDir, project.ProjectDirectory, workspaceBoundaryDir, msbuildProps);
                                if (resolvedDirectDll is not null && File.Exists(resolvedDirectDll))
                                {
                                    hintPaths.Add(resolvedDirectDll);
                                }
                            }
                        }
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
                    var exc = ProjectHealthAnalyzer.GetAttributeOrdinalIgnoreCase(el, "Exclude");
                    var rem = ProjectHealthAnalyzer.GetAttributeOrdinalIgnoreCase(el, "Remove");
                    if (!string.IsNullOrWhiteSpace(inc) || !string.IsNullOrWhiteSpace(rem))
                    {
                        compileDirectives.Add((inc, exc, rem, xmlDir));
                    }
                }
            }
        }

        // Skip unported 4.1 Mono / legacy pre-net6 projects (avoids IErrorTypeSymbol cascades per locked architecture decision);
        // allow net6.0-net10.0 CoreCLR TFMs when the project declares SPT 5.0 IL2CPP client references.
        if (!tfms.Any(ProjectHealthAnalyzer.IsModernCoreClrTargetFramework))
        {
            return [];
        }

        if (branchCtx.HasNet10Branch)
        {
            tfms = tfms.Where(ProjectHealthAnalyzer.IsNet10TargetFramework).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        else
        {
            tfms = tfms.Where(ProjectHealthAnalyzer.IsModernCoreClrTargetFramework).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        var declaresIl2CppClientReferences =
            project.HasClientReferences ||
            packageIds.Any(static id =>
                id.Equals("BepInEx.Unity.IL2CPP", StringComparison.OrdinalIgnoreCase) ||
                id.Equals("SPTushonka.Modules", StringComparison.OrdinalIgnoreCase) ||
                IsGameClassAnalyzerPackageId(id) ||
                id.StartsWith("Il2CppInterop.", StringComparison.OrdinalIgnoreCase) ||
                id.Equals("UnityEngine.Modules.IL2CPP", StringComparison.OrdinalIgnoreCase)) ||
            assemblyRefNames.Any(static name =>
                name.Equals("BepInEx.Unity.IL2CPP", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Il2CppInterop.", StringComparison.OrdinalIgnoreCase) ||
                (name.StartsWith("SPTushonka.", StringComparison.OrdinalIgnoreCase) &&
                 !ProjectHealthAnalyzer.IsServerPackageOrReference(name))) ||
            projectRefPaths.Any(static p =>
                ProjectHealthAnalyzer.IsIl2CppStubProjectReferenceName(Path.GetFileNameWithoutExtension(p)));

        if (!declaresIl2CppClientReferences)
        {
            return [];
        }

        var referencesGameClassAnalyzers = packageIds.Any(IsGameClassAnalyzerPackageId);

        var sourceFiles = ProjectHealthAnalyzer.CollectProjectCSharpFiles(
            project.ProjectDirectory,
            enableDefaultCompileItems,
            compileDirectives,
            workspaceBoundaryDir,
            msbuildProps);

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
            builtDllByCsproj,
            ref referencesGameClassAnalyzers);

        var preprocessorSymbols = ProjectHealthAnalyzer.BuildEffectivePreprocessorSymbols(unconditionalDefines, tfms);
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

        var hasGlobalUsingsGeneratedFile = sourceFiles.Any(static f =>
            f.EndsWith(".GlobalUsings.g.cs", StringComparison.OrdinalIgnoreCase));
        if ((implicitUsingsEnabled || extraGlobalUsings.Count > 0) && !hasGlobalUsingsGeneratedFile)
        {
            var synthesizedUsings = BuildSynthesizedGlobalUsingsSource(
                implicitUsingsEnabled,
                removedGlobalUsings,
                extraGlobalUsings);
            if (!string.IsNullOrWhiteSpace(synthesizedUsings))
            {
                var implicitUsingsTree = CSharpSyntaxTree.ParseText(
                    synthesizedUsings,
                    parseOptions,
                    path: "<SptIl2CppDoctor.ImplicitGlobalUsings.g.cs>");
                compilation = compilation.AddSyntaxTrees(implicitUsingsTree);
            }
        }

        if (referencesGameClassAnalyzers &&
            compilation.GetTypeByMetadataName("SPTushonka.GameClasses.GameClassAttribute") is null)
        {
            var gameClassStubTree = CSharpSyntaxTree.ParseText(
                GameClassAttributeStubSource,
                parseOptions,
                path: "<SptIl2CppDoctor.GameClassAttributes.g.cs>");
            compilation = compilation.AddSyntaxTrees(gameClassStubTree);
        }

        Exception? analyzerException = null;
        var analyzers = CreateEngineBAnalyzers();
        var withAnalyzers = compilation.WithAnalyzers(
            analyzers,
            new CompilationWithAnalyzersOptions(
                options: CliFullFidelityAnalyzerOptions,
                onAnalyzerException: (ex, _, _) => analyzerException ??= ex,
                concurrentAnalysis: true,
                logAnalyzerExecutionTime: false,
                reportSuppressedDiagnostics: true));

        var rawDiagnostics = withAnalyzers.GetAnalyzerDiagnosticsAsync().GetAwaiter().GetResult();
        if (analyzerException is not null)
        {
            throw new InvalidOperationException(
                $"Roslyn analyzer threw an unhandled exception while scanning '{project.CsprojPath}'.",
                analyzerException);
        }

        var hasBepInExIl2Cpp = compilation.ReferencedAssemblyNames.Any(static id =>
            string.Equals(id.Name, "BepInEx.Unity.IL2CPP", StringComparison.OrdinalIgnoreCase));
        roslynRanBepInExIl2Cpp = hasBepInExIl2Cpp;
        roslynRanIl2Cpp =
            hasBepInExIl2Cpp &&
            compilation.GetTypeByMetadataName("Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase") is not null;
        roslynRanTask =
            hasBepInExIl2Cpp &&
            compilation.GetTypeByMetadataName("Il2CppSystem.Threading.Tasks.Task") is not null;

        var results = new List<DoctorDiagnostic>(rawDiagnostics.Length);
        if (!rawDiagnostics.IsEmpty)
        {
            var semanticModels = new Dictionary<SyntaxTree, SemanticModel>();
            var orderedRaw = rawDiagnostics
                .OrderBy(static d => d.Location.SourceTree?.FilePath ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ThenBy(static d => d.Location.SourceSpan.Start)
                .ThenBy(static d => d.Id, StringComparer.Ordinal)
                .ToArray();

            var suppressedSharedPatchKeys = new HashSet<(string AssemblyName, string RuleId, string SourceType, string SourceMember)>();
            var activeSharedPatchKeys = new HashSet<(string AssemblyName, string RuleId, string SourceType, string SourceMember)>();

            foreach (var diag in orderedRaw)
            {
                var (filePath, line, column, endLine) = ExtractRoslynProvenance(diag.Location, project.CsprojPath);
                var (sourceType, sourceMember) = ResolveSourceSymbolContext(compilation, semanticModels, diag.Location);
                var normalizedMember = NormalizeSharedPatchSourceMember(sourceMember);

                if (diag.IsSuppressed)
                {
                    suppressedInSourceCount++;
                    if (IsSharedPatchRuleId(diag.Id) && sourceType is not null)
                    {
                        suppressedSharedPatchKeys.Add((project.AssemblyName, diag.Id, sourceType, normalizedMember));
                    }

                    continue;
                }

                if (IsSharedPatchRuleId(diag.Id) && sourceType is not null)
                {
                    activeSharedPatchKeys.Add((project.AssemblyName, diag.Id, sourceType, normalizedMember));
                }

                if (IsSharedPatchRuleId(diag.Id) &&
                    sourceType is not null &&
                    engineAPatchFindings.Contains((project.AssemblyName, diag.Id, sourceType, normalizedMember)))
                {
                    TryEnrichEngineADiagnosticProvenance(
                        existingDiagnostics,
                        project.AssemblyName,
                        diag.Id,
                        sourceType,
                        sourceMember,
                        filePath,
                        line,
                        column,
                        endLine);
                    continue;
                }

                var severity = MapSeverity(diag.Severity);
                var descriptor = RuleCatalog.GetOrCreate(diag.Id, severity, DiagnosticCertainty.ConfirmedTrap);
                var recommendedFix =
                    diag.Properties.TryGetValue("RecommendedFix", out var customFix) && !string.IsNullOrWhiteSpace(customFix)
                        ? customFix
                        : string.IsNullOrWhiteSpace(descriptor.DefaultRecommendedFix)
                            ? null
                            : descriptor.DefaultRecommendedFix;
                var message = diag.GetMessage(CultureInfo.InvariantCulture);

                if (string.Equals(diag.Id, RuleIds.Sptil003BepInDependencyRangeOrLegacyGuid, StringComparison.Ordinal) &&
                    line.HasValue)
                {
                    RemoveDuplicateLegacySptGuidDiagnostics(existingDiagnostics, filePath, line.Value, endLine ?? line.Value, message);
                }

                results.Add(new DoctorDiagnostic(
                    RuleId: diag.Id,
                    Severity: severity,
                    Certainty: descriptor.DefaultCertainty,
                    Message: message,
                    RecommendedFix: recommendedFix,
                    AssemblyName: project.AssemblyName,
                    AssemblyPath: null,
                    SourceType: sourceType,
                    SourceMember: sourceMember,
                    TargetAssembly: null,
                    TargetType: null,
                    TargetMember: null,
                    FilePath: filePath,
                    Line: line,
                    Column: column,
                    EndLine: endLine,
                    Category: descriptor.Category));
            }

            if (suppressedSharedPatchKeys.Count > 0)
            {
                suppressedSharedPatchKeys.ExceptWith(activeSharedPatchKeys);
                if (suppressedSharedPatchKeys.Count > 0)
                {
                    RemoveSuppressedEngineAPatchTwins(existingDiagnostics, suppressedSharedPatchKeys);
                }
            }
        }

        // BL-114 & BL-153/BL-155: Run .db/.pdata/imperative discovery on unbuilt projects AND built-project imperative parity + provenance backfill + [SuppressMessage] waivers
        if (sharedUniverse is not null && roslynRanIl2Cpp)
        {
            if (!builtDllByCsproj.ContainsKey(project.CsprojPath))
            {
                RoslynPatchDiscovery.AnalyzeUnbuiltCompilation(
                    compilation,
                    project,
                    sharedUniverse,
                    results,
                    unbuiltPatchAccumulator,
                    ref suppressedInSourceCount);
            }
            else
            {
                RoslynPatchDiscovery.AnalyzeBuiltCompilationParity(
                    compilation,
                    project,
                    sharedUniverse,
                    existingDiagnostics,
                    results,
                    unbuiltPatchAccumulator,
                    ref suppressedInSourceCount);
            }
        }

        return results;
    }

    private static void RemoveDuplicateLegacySptGuidDiagnostics(
        List<DoctorDiagnostic> existingDiagnostics,
        string sptil003FilePath,
        int sptil003StartLine,
        int sptil003EndLine,
        string sptil003Message)
    {
        for (var i = existingDiagnostics.Count - 1; i >= 0; i--)
        {
            var d = existingDiagnostics[i];
            if (!string.Equals(d.RuleId, RuleIds.LegacySptGuid, StringComparison.Ordinal) ||
                !d.Line.HasValue ||
                string.IsNullOrWhiteSpace(d.FilePath) ||
                string.IsNullOrWhiteSpace(d.TargetMember))
            {
                continue;
            }

            if (string.Equals(d.FilePath, sptil003FilePath, StringComparison.OrdinalIgnoreCase) &&
                d.Line.Value >= sptil003StartLine &&
                d.Line.Value <= sptil003EndLine &&
                sptil003Message.Contains(d.TargetMember, StringComparison.OrdinalIgnoreCase))
            {
                existingDiagnostics.RemoveAt(i);
            }
        }
    }

    private static void RemoveSuppressedEngineAPatchTwins(
        List<DoctorDiagnostic> existingDiagnostics,
        HashSet<(string AssemblyName, string RuleId, string SourceType, string SourceMember)> suppressedSharedPatchKeys)
    {
        for (var i = existingDiagnostics.Count - 1; i >= 0; i--)
        {
            var d = existingDiagnostics[i];
            if (d.AssemblyPath is null ||
                string.IsNullOrWhiteSpace(d.SourceType) ||
                !IsSharedPatchRuleId(d.RuleId))
            {
                continue;
            }

            if (suppressedSharedPatchKeys.Contains((
                    d.AssemblyName,
                    d.RuleId,
                    d.SourceType!,
                    NormalizeSharedPatchSourceMember(d.SourceMember))))
            {
                existingDiagnostics.RemoveAt(i);
            }
        }
    }

    private static string NormalizeSharedPatchSourceMember(string? sourceMember) =>
        string.IsNullOrWhiteSpace(sourceMember) ||
        string.Equals(sourceMember, "[HarmonyPatch]", StringComparison.Ordinal) ||
        string.Equals(sourceMember, "GetTargetMethod", StringComparison.Ordinal)
            ? string.Empty
            : sourceMember;

    private static (string FilePath, int? Line, int? Column, int? EndLine) ExtractRoslynProvenance(
        Location location,
        string fallbackCsprojPath)
    {
        if (!location.IsInSource)
        {
            return (fallbackCsprojPath, null, null, null);
        }

        var lineSpan = location.GetLineSpan();
        var filePath = !string.IsNullOrWhiteSpace(lineSpan.Path)
            ? lineSpan.Path
            : !string.IsNullOrWhiteSpace(location.SourceTree?.FilePath)
                ? location.SourceTree!.FilePath
                : fallbackCsprojPath;

        var startLine = lineSpan.StartLinePosition.Line + 1;
        var startColumn = lineSpan.StartLinePosition.Character + 1;
        var endLine = Math.Max(startLine, lineSpan.EndLinePosition.Line + 1);
        return (filePath, startLine, startColumn, endLine);
    }

    private static void TryEnrichEngineADiagnosticProvenance(
        List<DoctorDiagnostic> existingDiagnostics,
        string assemblyName,
        string ruleId,
        string sourceType,
        string? sourceMember,
        string filePath,
        int? line,
        int? column,
        int? endLine)
    {
        var normalizedTargetMember = NormalizeSharedPatchSourceMember(sourceMember);
        var fallbackIndex = -1;
        for (var i = 0; i < existingDiagnostics.Count; i++)
        {
            var d = existingDiagnostics[i];
            if (d.FilePath is not null ||
                !string.Equals(d.AssemblyName, assemblyName, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(d.RuleId, ruleId, StringComparison.Ordinal) ||
                !string.Equals(d.SourceType, sourceType, StringComparison.Ordinal))
            {
                continue;
            }

            if (string.Equals(NormalizeSharedPatchSourceMember(d.SourceMember), normalizedTargetMember, StringComparison.Ordinal))
            {
                existingDiagnostics[i] = d with
                {
                    FilePath = filePath,
                    Line = line,
                    Column = column,
                    EndLine = endLine,
                };
                return;
            }

            if (fallbackIndex < 0)
            {
                fallbackIndex = i;
            }
        }

        if (fallbackIndex >= 0)
        {
            existingDiagnostics[fallbackIndex] = existingDiagnostics[fallbackIndex] with
            {
                FilePath = filePath,
                Line = line,
                Column = column,
                EndLine = endLine,
            };
        }
    }

    internal static ImmutableArray<DiagnosticAnalyzer> CreateEngineBAnalyzers() =>
    [
        new PluginLifecycleAnalyzer(),
        new BepInDependencyAnalyzer(),
        new HarmonyPatchSafetyAnalyzer(),
        new ClassInjectionAnalyzer(),
        new Il2CppTypeBoundaryAnalyzer(),
        new AddDisposableAnalyzer(),
        new Il2CppValueTypeMutationAnalyzer(),
        new NativeJsonModelAnalyzer(),
        new ManagedJsonOnIl2CppAnalyzer(),
        new Il2CppThreadScopeAnalyzer(),
        new Il2CppFieldReflectionAnalyzer(),
        new Il2CppTaskAwaitAnalyzer(),
        new Il2CppInterfaceRegistrationAnalyzer(),
        new Il2CppGenericCustomEnumAnalyzer(),
        new Il2CppOutBufferArrayAnalyzer(),
        new Il2CppConditionalWeakTableAnalyzer(),
        new Il2CppReflectionTypeArrayAnalyzer(),
        new Il2CppInterfaceEqualityAnalyzer(),
        new Il2CppNullValueTypeSetterAnalyzer(),
        new PlainClassImplementsIl2CppInterfaceAnalyzer(),
        new Il2CppManagedLockAnalyzer(),
        new Il2CppConstructorLookupAnalyzer(),
    ];

    private static readonly string[] DefaultSdkImplicitGlobalUsings =
    [
        "System",
        "System.Collections.Generic",
        "System.IO",
        "System.Linq",
        "System.Net.Http",
        "System.Threading",
        "System.Threading.Tasks",
    ];

    private static string BuildSynthesizedGlobalUsingsSource(
        bool implicitUsingsEnabled,
        HashSet<string> removedGlobalUsings,
        List<(string NamespaceOrType, bool IsStatic, string? Alias)> extraGlobalUsings)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/>");
        var emittedAny = false;

        if (implicitUsingsEnabled)
        {
            foreach (var ns in DefaultSdkImplicitGlobalUsings)
            {
                if (!removedGlobalUsings.Contains(ns))
                {
                    sb.Append("global using global::").Append(ns).AppendLine(";");
                    emittedAny = true;
                }
            }
        }

        foreach (var (nsOrType, isStatic, alias) in extraGlobalUsings)
        {
            if (removedGlobalUsings.Contains(nsOrType) || !IsValidGlobalUsingIdentifierPath(nsOrType))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(alias) && SyntaxFacts.IsValidIdentifier(alias))
            {
                sb.Append("global using ").Append(alias).Append(" = global::").Append(nsOrType).AppendLine(";");
                emittedAny = true;
            }
            else if (isStatic)
            {
                sb.Append("global using static global::").Append(nsOrType).AppendLine(";");
                emittedAny = true;
            }
            else
            {
                sb.Append("global using global::").Append(nsOrType).AppendLine(";");
                emittedAny = true;
            }
        }

        return emittedAny ? sb.ToString() : string.Empty;
    }

    private static bool IsValidGlobalUsingIdentifierPath(string nsOrType)
    {
        var segments = nsOrType.Split('.');
        if (segments.Length == 0)
        {
            return false;
        }

        foreach (var seg in segments)
        {
            if (!SyntaxFacts.IsValidIdentifier(seg))
            {
                return false;
            }
        }

        return true;
    }

    private const string GameClassAttributeStubSource = """
        // <auto-generated/>
        #nullable enable

        namespace SPTushonka.GameClasses
        {
            [global::System.AttributeUsage(global::System.AttributeTargets.Class, Inherited = false)]
            internal sealed class GameClassAttribute : global::System.Attribute;

            [global::System.AttributeUsage(global::System.AttributeTargets.Property)]
            internal sealed class GameFieldAttribute(string? name = null) : global::System.Attribute
            {
                public string? Name { get; } = name;
            }

            [global::System.AttributeUsage(global::System.AttributeTargets.Property)]
            internal sealed class GameComponentAttribute(string? name = null) : global::System.Attribute
            {
                public string? Name { get; } = name;
            }
        }
        """;

    private static bool IsGameClassAnalyzerPackageId(string pkgId) =>
        pkgId.Equals("SPTushonka.Analyzers.IL2CPP", StringComparison.OrdinalIgnoreCase) ||
        pkgId.Equals("EscapeFromTushonka.GameLibs", StringComparison.OrdinalIgnoreCase);

    private sealed class FullCoexistenceAnalyzerConfigOptionsProvider : AnalyzerConfigOptionsProvider
    {
        public static readonly FullCoexistenceAnalyzerConfigOptionsProvider Instance = new();

        public override AnalyzerConfigOptions GlobalOptions => FullCoexistenceGlobalAnalyzerConfigOptions.Instance;

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => EmptyAnalyzerConfigOptions.Instance;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => EmptyAnalyzerConfigOptions.Instance;
    }

    private sealed class FullCoexistenceGlobalAnalyzerConfigOptions : AnalyzerConfigOptions
    {
        private const string CoexistenceModeKey = "build_property.SptIl2CppDoctorCoexistenceMode";
        private static readonly string[] AllKeys = [CoexistenceModeKey];

        public static readonly FullCoexistenceGlobalAnalyzerConfigOptions Instance = new();

        public override IEnumerable<string> Keys => AllKeys;

        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value)
        {
            if (KeyComparer.Equals(key, CoexistenceModeKey))
            {
                value = "full";
                return true;
            }

            value = null;
            return false;
        }
    }

    private sealed class EmptyAnalyzerConfigOptions : AnalyzerConfigOptions
    {
        public static readonly EmptyAnalyzerConfigOptions Instance = new();

        public override IEnumerable<string> Keys => [];

        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value)
        {
            value = null;
            return false;
        }
    }

    private readonly record struct AssemblyRefIdentity(
        string AssemblyName,
        string PublicKeyHex,
        bool IsIl2CppInteropAssembly);

    private static bool TryReadEcma335AssemblyIdentity(string dllPath, out AssemblyRefIdentity identity)
    {
        identity = default;
        try
        {
            using var stream = File.OpenRead(dllPath);
            using var peReader = new PEReader(stream);
            if (!peReader.HasMetadata)
            {
                return false;
            }

            var metadataReader = peReader.GetMetadataReader();
            var assemblyName = Path.GetFileNameWithoutExtension(dllPath);
            var publicKeyHex = string.Empty;

            if (metadataReader.IsAssembly)
            {
                var asmDef = metadataReader.GetAssemblyDefinition();
                var rawName = metadataReader.GetString(asmDef.Name);
                if (!string.IsNullOrWhiteSpace(rawName))
                {
                    assemblyName = rawName;
                }

                var publicKeyBytes = metadataReader.GetBlobBytes(asmDef.PublicKey);
                if (publicKeyBytes.Length > 0)
                {
                    publicKeyHex = Convert.ToHexString(publicKeyBytes);
                }
            }

            var isIl2CppInteropAssembly = false;
            foreach (var asmRefHandle in metadataReader.AssemblyReferences)
            {
                var refName = metadataReader.GetString(metadataReader.GetAssemblyReference(asmRefHandle).Name);
                if (refName.Equals("Il2CppInterop.Runtime", StringComparison.OrdinalIgnoreCase) ||
                    refName.Equals("Il2CppInterop.Common", StringComparison.OrdinalIgnoreCase))
                {
                    isIl2CppInteropAssembly = true;
                    break;
                }
            }

            identity = new AssemblyRefIdentity(
                assemblyName.ToUpperInvariant(),
                publicKeyHex,
                isIl2CppInteropAssembly);
            return true;
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static List<MetadataReference> BuildProjectMetadataReferences(
        ProjectHealthAnalyzer.DiscoveredProject project,
        string workspaceBoundaryDir,
        string? spt5Dir,
        IReadOnlyList<string> hintPaths,
        IReadOnlyList<string> projectRefPaths,
        Dictionary<string, string> builtDllByCsproj,
        ref bool referencesGameClassAnalyzers)
    {
        var references = new List<MetadataReference>(CoreFrameworkReferences.Value.Count + 64);
        var seenCoreFrameworkNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenIdentities = new HashSet<AssemblyRefIdentity>();

        foreach (var coreRef in CoreFrameworkReferences.Value)
        {
            if (coreRef is PortableExecutableReference { FilePath: { } fp })
            {
                seenCoreFrameworkNames.Add(Path.GetFileNameWithoutExtension(fp));
            }
            else if (coreRef.Display is { } display && !string.IsNullOrWhiteSpace(display))
            {
                seenCoreFrameworkNames.Add(Path.GetFileNameWithoutExtension(display));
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
                fileName.Equals("GameAssembly.dll", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (!TryReadEcma335AssemblyIdentity(dllPath, out var identity))
            {
                return;
            }

            if (!identity.IsIl2CppInteropAssembly &&
                seenCoreFrameworkNames.Contains(identity.AssemblyName))
            {
                return;
            }

            if (!seenIdentities.Add(identity))
            {
                return;
            }

            references.Add(MetadataReference.CreateFromFile(dllPath));
        }

        void AddDirectoryDlls(string dir)
        {
            if (!Directory.Exists(dir))
            {
                return;
            }

            foreach (var dll in Directory.EnumerateFiles(dir, "*.dll", SearchOption.TopDirectoryOnly)
                         .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase))
            {
                TryAddDll(dll);
            }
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

            var fallbackRef = ProjectHealthAnalyzer.BuildDiscoveredProject(projRefCsproj, workspaceBoundaryDir);
            if (TryFindCompiledProjectDll(fallbackRef, workspaceBoundaryDir) is { } discoveredRefDll)
            {
                TryAddDll(discoveredRefDll);
            }
        }

        var hasValidSpt5Dir = !string.IsNullOrWhiteSpace(spt5Dir) && Directory.Exists(spt5Dir);
        var trimmedSpt5Dir = hasValidSpt5Dir
            ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(spt5Dir!))
            : null;
        var spt5BepInExDir = trimmedSpt5Dir is not null ? Path.Combine(trimmedSpt5Dir, "BepInEx") : null;
        var spt5ExplicitInteropDir = spt5BepInExDir is not null ? Path.Combine(spt5BepInExDir, "interop") : null;
        var isDirectInteropDir = trimmedSpt5Dir is not null && !Directory.Exists(spt5BepInExDir!);

        // Load full non-hollowed game interop DLLs first when --spt-dir is supplied (including direct .../BepInEx/interop
        // paths) so private game members and NativeFieldInfoPtr_* metadata remain available ahead of hollowed
        // project.assets.json ref stubs, while distinct AssemblyRefIdentity keys still allow managed NuGet assemblies
        // (e.g. Newtonsoft.Json) from project.assets.json to load alongside IL2CPP interop.
        if (hasValidSpt5Dir)
        {
            if (Directory.Exists(spt5ExplicitInteropDir!))
            {
                AddDirectoryDlls(spt5ExplicitInteropDir!);
            }
            else if (isDirectInteropDir)
            {
                AddDirectoryDlls(trimmedSpt5Dir!);
            }
        }

        // Prefer restored NuGet compile assets (e.g. fresh SPTushonka.Modules / BepInEx.Unity.IL2CPP / managed Newtonsoft.Json)
        // over potentially stale local SPTushonka.* or BepInEx/core DLLs in --spt-dir.
        var assetsJsonPath = Path.Combine(project.ProjectDirectory, "obj", "project.assets.json");
        if (File.Exists(assetsJsonPath))
        {
            TryAppendNuGetAssetsReferences(assetsJsonPath, TryAddDll, ref referencesGameClassAnalyzers);
        }

        if (hasValidSpt5Dir && trimmedSpt5Dir is not null)
        {
            var fallbackSpt5Dirs = new List<string>
            {
                Path.Combine(trimmedSpt5Dir, "BepInEx", "core"),
                Path.Combine(trimmedSpt5Dir, "BepInEx", "plugins", "sptushonka"),
            };

            if (isDirectInteropDir &&
                Path.GetFileName(trimmedSpt5Dir).Equals("interop", StringComparison.OrdinalIgnoreCase) &&
                Path.GetDirectoryName(trimmedSpt5Dir) is { } parentBepInExDir &&
                Path.GetFileName(parentBepInExDir).Equals("BepInEx", StringComparison.OrdinalIgnoreCase))
            {
                fallbackSpt5Dirs.Add(Path.Combine(parentBepInExDir, "core"));
                fallbackSpt5Dirs.Add(Path.Combine(parentBepInExDir, "plugins", "sptushonka"));
            }

            fallbackSpt5Dirs.Add(trimmedSpt5Dir);

            foreach (var dir in fallbackSpt5Dirs)
            {
                AddDirectoryDlls(dir);
            }
        }

        return references;
    }

    private static void TryAppendNuGetAssetsReferences(
        string assetsJsonPath,
        Action<string> addDll,
        ref bool referencesGameClassAnalyzers)
    {
        try
        {
            using var stream = File.OpenRead(assetsJsonPath);
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;

            if (root.TryGetProperty("libraries", out var librariesObj) &&
                librariesObj.ValueKind == JsonValueKind.Object)
            {
                foreach (var libProp in librariesObj.EnumerateObject())
                {
                    var slashIdx = libProp.Name.IndexOf('/', StringComparison.Ordinal);
                    var libId = slashIdx > 0 ? libProp.Name[..slashIdx] : libProp.Name;
                    if (IsGameClassAnalyzerPackageId(libId))
                    {
                        referencesGameClassAnalyzers = true;
                        break;
                    }
                }
            }

            if (!root.TryGetProperty("targets", out var targetsObj) ||
                targetsObj.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            JsonElement? selectedTargetElement = null;
            var selectedMajor = -1;
            foreach (var targetProp in targetsObj.EnumerateObject())
            {
                if (targetProp.Value.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var slashIdx = targetProp.Name.IndexOf('/', StringComparison.Ordinal);
                var targetTfm = slashIdx > 0 ? targetProp.Name[..slashIdx] : targetProp.Name;
                if (ProjectHealthAnalyzer.TryParseModernCoreClrMajorVersion(targetTfm, out var major) &&
                    major > selectedMajor)
                {
                    selectedMajor = major;
                    selectedTargetElement = targetProp.Value;
                    if (major == 10)
                    {
                        break;
                    }
                }
            }

            if (selectedTargetElement is not { } selectedTarget)
            {
                return;
            }

            string[] packageFolders = [];
            if (root.TryGetProperty("packageFolders", out var foldersObj) &&
                foldersObj.ValueKind == JsonValueKind.Object)
            {
                packageFolders = foldersObj.EnumerateObject()
                    .Select(static p => p.Name)
                    .Where(Directory.Exists)
                    .ToArray();
            }

            foreach (var pkgProp in selectedTarget.EnumerateObject())
            {
                var slashIdx = pkgProp.Name.IndexOf('/', StringComparison.Ordinal);
                if (slashIdx <= 0 || pkgProp.Value.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var pkgId = pkgProp.Name[..slashIdx];
                if (IsGameClassAnalyzerPackageId(pkgId))
                {
                    referencesGameClassAnalyzers = true;
                }

                if (packageFolders.Length == 0 ||
                    !pkgProp.Value.TryGetProperty("compile", out var compileGroup) ||
                    compileGroup.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var pkgIdLower = pkgId.ToLowerInvariant();
                var pkgVerLower = pkgProp.Name[(slashIdx + 1)..].ToLowerInvariant();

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

    private static List<MetadataReference> LoadCoreFrameworkReferences() =>
        LoadCoreFrameworkReferences(AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string);

    internal static List<MetadataReference> LoadCoreFrameworkReferences(string? trustedPlatformAssemblies)
    {
        var trusted = trustedPlatformAssemblies ?? string.Empty;
        var trustedEntries = trusted.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        var coreLibPath = trustedEntries.FirstOrDefault(static p =>
            Path.GetFileName(p).Equals("System.Private.CoreLib.dll", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(p));
        var coreLibDir = coreLibPath is not null ? Path.GetDirectoryName(coreLibPath) : null;

        var references = new List<MetadataReference>();
        var seenFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var path in trustedEntries)
        {
            if (!File.Exists(path))
            {
                continue;
            }

            var fileName = Path.GetFileName(path);
            var inSharedFramework = coreLibDir is not null
                ? string.Equals(Path.GetDirectoryName(path), coreLibDir, StringComparison.OrdinalIgnoreCase)
                : IsCoreFrameworkAssemblyFileName(fileName);

            if (inSharedFramework && seenFileNames.Add(fileName))
            {
                references.Add(MetadataReference.CreateFromFile(path));
            }
        }

        // PublishSingleFile=true bundles BCL assemblies into the host executable (zero disk BCL .dlls in TRUSTED_PLATFORM_ASSEMBLIES).
        // Fall back to in-memory raw ECMA-335 metadata pointers via AssemblyExtensions.TryGetRawMetadata.
        if (!seenFileNames.Contains("System.Private.CoreLib.dll") ||
            !seenFileNames.Contains("System.Runtime.dll") ||
            !seenFileNames.Contains("netstandard.dll"))
        {
            AppendRawMetadataCoreFrameworkReferences(trusted, references, seenFileNames);
        }

        return references;
    }

    private static bool IsCoreFrameworkAssemblyFileName(string fileName) =>
        fileName.StartsWith("System.", StringComparison.OrdinalIgnoreCase) ||
        fileName.Equals("mscorlib.dll", StringComparison.OrdinalIgnoreCase) ||
        fileName.Equals("netstandard.dll", StringComparison.OrdinalIgnoreCase) ||
        fileName.Equals("Microsoft.CSharp.dll", StringComparison.OrdinalIgnoreCase) ||
        fileName.Equals("Microsoft.Win32.Primitives.dll", StringComparison.OrdinalIgnoreCase) ||
        fileName.Equals("Microsoft.Win32.Registry.dll", StringComparison.OrdinalIgnoreCase);

    private static void AppendRawMetadataCoreFrameworkReferences(
        string trustedPlatformAssemblies,
        List<MetadataReference> references,
        HashSet<string> seenFileNames)
    {
        var candidateSimpleNames = new HashSet<string>(
            SingleFileFallbackFrameworkAssemblyNames,
            StringComparer.OrdinalIgnoreCase);

        foreach (var rawEntry in trustedPlatformAssemblies.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var fileName = Path.GetFileName(rawEntry);
            if (!string.IsNullOrWhiteSpace(fileName) && IsCoreFrameworkAssemblyFileName(fileName))
            {
                var simpleName = Path.GetFileNameWithoutExtension(fileName);
                if (!string.IsNullOrWhiteSpace(simpleName))
                {
                    candidateSimpleNames.Add(simpleName);
                }
            }
        }

        foreach (var simpleName in candidateSimpleNames.OrderBy(static n => n, StringComparer.OrdinalIgnoreCase))
        {
            var virtualFileName = $"{simpleName}.dll";
            if (seenFileNames.Contains(virtualFileName))
            {
                continue;
            }

            Assembly? loaded;
            try
            {
                loaded = Assembly.Load(new AssemblyName(simpleName));
            }
            catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or BadImageFormatException)
            {
                continue;
            }

            if (TryCreateRawMetadataReference(loaded, virtualFileName) is { } peRef &&
                seenFileNames.Add(virtualFileName))
            {
                references.Add(peRef);
            }
        }

        var loadedDomainAssemblies = AppDomain.CurrentDomain.GetAssemblies()
            .Where(static a => !a.IsDynamic)
            .Select(static a => (Assembly: a, SimpleName: a.GetName().Name))
            .Where(static pair => !string.IsNullOrWhiteSpace(pair.SimpleName))
            .OrderBy(static pair => pair.SimpleName, StringComparer.OrdinalIgnoreCase);

        foreach (var (assembly, simpleName) in loadedDomainAssemblies)
        {
            var virtualFileName = $"{simpleName!}.dll";
            if (!IsCoreFrameworkAssemblyFileName(virtualFileName) || seenFileNames.Contains(virtualFileName))
            {
                continue;
            }

            if (TryCreateRawMetadataReference(assembly, virtualFileName) is { } peRef &&
                seenFileNames.Add(virtualFileName))
            {
                references.Add(peRef);
            }
        }
    }

    private static unsafe PortableExecutableReference? TryCreateRawMetadataReference(
        Assembly assembly,
        string virtualFileName)
    {
        if (assembly.IsDynamic)
        {
            return null;
        }

        byte* blob;
        int length;
        try
        {
            if (!assembly.TryGetRawMetadata(out blob, out length) || blob is null || length <= 0)
            {
                return null;
            }
        }
        catch (NotSupportedException)
        {
            return null;
        }

        ModuleMetadata? moduleMetadata = null;
        AssemblyMetadata? assemblyMetadata = null;
        try
        {
            moduleMetadata = ModuleMetadata.CreateFromMetadata((IntPtr)blob, length);
            assemblyMetadata = AssemblyMetadata.Create(moduleMetadata);
            var reference = assemblyMetadata.GetReference(filePath: virtualFileName, display: virtualFileName);
            PinnedRawMetadataOwners.Add((assembly, assemblyMetadata));
            return reference;
        }
        catch
        {
            if (assemblyMetadata is not null)
            {
                assemblyMetadata.Dispose();
            }
            else
            {
                moduleMetadata?.Dispose();
            }

            throw;
        }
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

        if (expanded.Contains("$(", StringComparison.Ordinal) ||
            ProjectHealthAnalyzer.IsUnsafeUncOrDevicePath(expanded))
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
            if (current is VariableDeclaratorSyntax { Parent.Parent: BaseFieldDeclarationSyntax } or BaseMethodDeclarationSyntax or BasePropertyDeclarationSyntax or BaseTypeDeclarationSyntax or DelegateDeclarationSyntax)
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
            RuleIds.Sptil009GenericSharedBody or
            RuleIds.Sptil035InheritedPatchReflectedType or
            RuleIds.Sptil037CoroutinePrefixSkipWithoutResult;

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
        const int maxOutputProbeDepth = 8;
        var fileName = $"{project.AssemblyName}.dll";
        var candidates = new List<(string Path, int TfmMatchRank)>();
        var projectTfms = project.TargetFrameworks ?? [];
        var canonicalWorkspaceBoundary = ProjectHealthAnalyzer.TryCanonicalizeDirectoryForCycleGuard(workspaceBoundaryDir);

        void CollectFrom(string searchRoot)
        {
            if (!Directory.Exists(searchRoot))
            {
                return;
            }

            var visitedDirs = new HashSet<string>(ProjectHealthAnalyzer.FileSystemPathComparer);
            var stack = new Stack<(string Dir, int Depth)>();
            var fullSearchRoot = Path.GetFullPath(searchRoot);
            var canonicalRoot = ProjectHealthAnalyzer.TryCanonicalizeDirectoryForCycleGuard(fullSearchRoot);
            if (!IsWithinWorkspaceBoundary(canonicalRoot, canonicalWorkspaceBoundary))
            {
                return;
            }

            visitedDirs.Add(canonicalRoot);
            stack.Push((fullSearchRoot, 0));

            while (stack.Count > 0)
            {
                var (dir, depth) = stack.Pop();
                IEnumerable<string> matchingDlls;
                try
                {
                    matchingDlls = Directory.EnumerateFiles(dir, fileName, new EnumerationOptions
                    {
                        RecurseSubdirectories = false,
                        MatchCasing = MatchCasing.CaseInsensitive,
                    });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                foreach (var dll in matchingDlls)
                {
                    if (IsReferenceAssemblySubdirectory(dll) ||
                        !IsResolvedFileWithinWorkspaceBoundary(dll, canonicalWorkspaceBoundary))
                    {
                        continue;
                    }

                    bool hasMetadata;
                    try
                    {
                        hasMetadata = HasEcma335Metadata(dll);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        continue;
                    }

                    if (!hasMetadata)
                    {
                        continue;
                    }

                    var fullDll = Path.GetFullPath(dll);
                    var tfmMatchRank = EvaluateCompiledDllTargetFrameworkMatch(fullDll, searchRoot, projectTfms);
                    if (tfmMatchRank < 0)
                    {
                        continue;
                    }

                    candidates.Add((fullDll, tfmMatchRank));
                }

                if (depth >= maxOutputProbeDepth)
                {
                    continue;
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
                    var subLeaf = Path.GetFileName(Path.TrimEndingDirectorySeparator(sub));
                    if (IsExcludedOutputProbeDirectoryName(subLeaf))
                    {
                        continue;
                    }

                    var canonicalSub = ProjectHealthAnalyzer.TryCanonicalizeDirectoryForCycleGuard(sub);
                    if (!IsWithinWorkspaceBoundary(canonicalSub, canonicalWorkspaceBoundary))
                    {
                        continue;
                    }

                    if (visitedDirs.Add(canonicalSub))
                    {
                        stack.Push((sub, depth + 1));
                    }
                }
            }
        }

        var probedRoots = new HashSet<string>(ProjectHealthAnalyzer.FileSystemPathComparer);
        void CollectOnceFrom(string? searchRoot)
        {
            if (string.IsNullOrWhiteSpace(searchRoot))
            {
                return;
            }

            string full;
            try
            {
                full = Path.GetFullPath(searchRoot);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return;
            }

            var canonical = ProjectHealthAnalyzer.TryCanonicalizeDirectoryForCycleGuard(full);
            if (!IsWithinWorkspaceBoundary(canonical, canonicalWorkspaceBoundary))
            {
                return;
            }

            if (probedRoots.Add(canonical))
            {
                CollectFrom(full);
            }
        }

        CollectOnceFrom(Path.Combine(project.ProjectDirectory, "bin"));
        CollectOnceFrom(Path.Combine(workspaceBoundaryDir, "Build"));

        // BL-153: Probe MSBuild artifacts/bin/ (UseArtifactsOutput / ArtifactsPath) and custom <OutputPath> / <BaseOutputPath>
        var layout = ProjectHealthAnalyzer.GetOutputLayout(project);
        foreach (var artSpec in layout.ArtifactsPaths)
        {
            foreach (var root in ResolveCustomOutputProbeRoots(artSpec.RawValue, artSpec.DefiningDirectory, project, workspaceBoundaryDir, canonicalWorkspaceBoundary))
            {
                var projectPivotDir = Path.Combine(root, "bin", project.ProjectName);
                if (Directory.Exists(projectPivotDir))
                {
                    CollectOnceFrom(projectPivotDir);
                }
                else
                {
                    CollectOnceFrom(Path.Combine(root, "bin"));
                }
            }
        }

        if (layout.UseArtifactsOutput && !string.IsNullOrWhiteSpace(layout.UseArtifactsOutputDirectory))
        {
            var projectPivotDir = Path.Combine(layout.UseArtifactsOutputDirectory, "artifacts", "bin", project.ProjectName);
            if (Directory.Exists(projectPivotDir))
            {
                CollectOnceFrom(projectPivotDir);
            }
            else
            {
                CollectOnceFrom(Path.Combine(layout.UseArtifactsOutputDirectory, "artifacts", "bin"));
            }
        }

        foreach (var ancestorDir in ProjectHealthAnalyzer.EnumerateAncestorsUpToBoundary(project.ProjectDirectory, workspaceBoundaryDir))
        {
            var ancestorArtifactsBin = Path.Combine(ancestorDir, "artifacts", "bin");
            if (layout.UseArtifactsOutput || Directory.Exists(ancestorArtifactsBin))
            {
                CollectOnceFrom(Path.Combine(ancestorArtifactsBin, project.ProjectName));
            }
        }

        foreach (var outSpec in layout.OutputPaths)
        {
            foreach (var root in ResolveCustomOutputProbeRoots(outSpec.RawValue, outSpec.DefiningDirectory, project, workspaceBoundaryDir, canonicalWorkspaceBoundary))
            {
                CollectOnceFrom(root);
            }
        }

        foreach (var baseOutSpec in layout.BaseOutputPaths)
        {
            foreach (var root in ResolveCustomOutputProbeRoots(baseOutSpec.RawValue, baseOutSpec.DefiningDirectory, project, workspaceBoundaryDir, canonicalWorkspaceBoundary))
            {
                CollectOnceFrom(root);
            }
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        return candidates
            .OrderByDescending(static c => c.TfmMatchRank)
            .ThenByDescending(static c => File.GetLastWriteTimeUtc(c.Path))
            .ThenByDescending(static c => c.Path.Contains("Release", StringComparison.OrdinalIgnoreCase))
            .ThenBy(static c => c.Path, StringComparer.OrdinalIgnoreCase)
            .First()
            .Path;
    }

    private static bool IsExcludedOutputProbeDirectoryName(string leafName) =>
        leafName.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
        leafName.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
        leafName.Equals(".vs", StringComparison.OrdinalIgnoreCase) ||
        leafName.Equals(".hg", StringComparison.OrdinalIgnoreCase) ||
        leafName.Equals(".svn", StringComparison.OrdinalIgnoreCase) ||
        leafName.Equals("node_modules", StringComparison.OrdinalIgnoreCase);

    private static bool IsWithinWorkspaceBoundary(string canonicalDir, string canonicalBoundary)
    {
        var cmp = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (string.Equals(canonicalDir, canonicalBoundary, cmp))
        {
            return true;
        }

        var prefix = canonicalBoundary.EndsWith(Path.DirectorySeparatorChar)
            ? canonicalBoundary
            : canonicalBoundary + Path.DirectorySeparatorChar;
        return canonicalDir.StartsWith(prefix, cmp);
    }

    private static bool IsResolvedFileWithinWorkspaceBoundary(string filePath, string canonicalBoundary)
    {
        string resolvedFile;
        try
        {
            resolvedFile = Path.GetFullPath(filePath);
            var fileInfo = new FileInfo(resolvedFile);
            if (fileInfo.ResolveLinkTarget(returnFinalTarget: true) is { } target)
            {
                resolvedFile = Path.GetFullPath(target.FullName);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }

        var parentDir = Path.GetDirectoryName(resolvedFile);
        if (string.IsNullOrEmpty(parentDir))
        {
            return false;
        }

        var canonicalParent = ProjectHealthAnalyzer.TryCanonicalizeDirectoryForCycleGuard(parentDir);
        return IsWithinWorkspaceBoundary(canonicalParent, canonicalBoundary);
    }

    private static IEnumerable<string> ResolveCustomOutputProbeRoots(
        string rawPath,
        string definingDir,
        ProjectHealthAnalyzer.DiscoveredProject project,
        string workspaceBoundaryDir,
        string canonicalWorkspaceBoundary)
    {
        if (string.IsNullOrWhiteSpace(rawPath) || ProjectHealthAnalyzer.IsUnsafeUncOrDevicePath(rawPath))
        {
            yield break;
        }

        var canonicalProjectDir = ProjectHealthAnalyzer.TryCanonicalizeDirectoryForCycleGuard(project.ProjectDirectory);
        var pathCmp = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        var substituted = rawPath.Trim()
            .Replace("$(MSBuildThisFileDirectory)", definingDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            .Replace("$(MSBuildProjectDirectory)", project.ProjectDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            .Replace("$(ProjectDir)", project.ProjectDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            .Replace("$(SolutionDir)", workspaceBoundaryDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            .Replace("$(AssemblyName)", project.AssemblyName, StringComparison.OrdinalIgnoreCase)
            .Replace("$(MSBuildProjectName)", project.ProjectName, StringComparison.OrdinalIgnoreCase)
            .Replace("$(ProjectName)", project.ProjectName, StringComparison.OrdinalIgnoreCase);

        var candidates = new List<string>();
        if (substituted.Contains("$(Configuration)", StringComparison.OrdinalIgnoreCase))
        {
            candidates.Add(substituted.Replace("$(Configuration)", "Release", StringComparison.OrdinalIgnoreCase));
            candidates.Add(substituted.Replace("$(Configuration)", "Debug", StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            candidates.Add(substituted);
        }

        foreach (var cand in candidates)
        {
            var cleaned = cand;
            var wasMacroStripped = false;
            var macroIdx = cleaned.IndexOf("$(", StringComparison.Ordinal);
            if (macroIdx >= 0)
            {
                // Strip from the first remaining unexpanded $(...) segment back to a clean parent directory
                var prefix = cleaned[..macroIdx];
                var lastSep = prefix.LastIndexOfAny(['\\', '/']);
                if (lastSep <= 0)
                {
                    continue;
                }

                cleaned = prefix[..lastSep];
                wasMacroStripped = true;
            }

            // Never allow bare Windows drive-relative specifiers like 'C:' (which resolve to process CWD on C:)
            if (string.IsNullOrWhiteSpace(cleaned) ||
                (cleaned.Length == 2 && char.IsAsciiLetter(cleaned[0]) && cleaned[1] == ':') ||
                ProjectHealthAnalyzer.IsUnsafeUncOrDevicePath(cleaned))
            {
                continue;
            }

            var normalized = cleaned
                .Replace('\\', Path.DirectorySeparatorChar)
                .Replace('/', Path.DirectorySeparatorChar);
            string resolved;
            try
            {
                resolved = Path.GetFullPath(Path.Combine(definingDir, normalized));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            var canonicalResolved = ProjectHealthAnalyzer.TryCanonicalizeDirectoryForCycleGuard(resolved);
            if (!IsWithinWorkspaceBoundary(canonicalResolved, canonicalWorkspaceBoundary))
            {
                continue;
            }

            // Macro-stripped fallbacks (e.g. '.\$(UnknownMacro)') must not degrade into crawling the entire project or workspace root
            if (wasMacroStripped &&
                (string.Equals(canonicalResolved, canonicalProjectDir, pathCmp) ||
                 string.Equals(canonicalResolved, canonicalWorkspaceBoundary, pathCmp)))
            {
                continue;
            }

            yield return resolved;
        }
    }

    private static string? TryBuildStaleCompiledDllNotice(
        ProjectHealthAnalyzer.DiscoveredProject project,
        string compiledDllPath,
        string workspaceBoundaryDir)
    {
        DateTime dllMtimeUtc;
        try
        {
            dllMtimeUtc = File.GetLastWriteTimeUtc(compiledDllPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        var threshold = dllMtimeUtc + TimeSpan.FromSeconds(2);
        var newestTime = DateTime.MinValue;
        string? newestPath = null;

        void CheckFile(string filePath)
        {
            if (IsInsideObjDirectory(filePath, workspaceBoundaryDir))
            {
                return;
            }

            try
            {
                if (!File.Exists(filePath))
                {
                    return;
                }

                var mtime = File.GetLastWriteTimeUtc(filePath);
                if (mtime > threshold && mtime > newestTime)
                {
                    newestTime = mtime;
                    newestPath = filePath;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Ignore unreadable files
            }
        }

        var layout = ProjectHealthAnalyzer.GetOutputLayout(project);
        foreach (var xmlFile in layout.XmlChainPaths)
        {
            CheckFile(xmlFile);
        }

        CheckFile(project.CsprojPath);

        if (Directory.Exists(project.ProjectDirectory))
        {
            foreach (var csFile in ProjectHealthAnalyzer.EnumerateNonBuildFiles(
                         project.ProjectDirectory,
                         "*.cs",
                         excludeNestedProjectDirectories: true))
            {
                CheckFile(csFile);
            }
        }

        if (newestPath is null)
        {
            return null;
        }

        return $"Compiled '{Path.GetFileName(compiledDllPath)}' is older than source '{Path.GetFileName(newestPath)}' — run 'dotnet build' to refresh compiled-IL and diff-api checks.";
    }

    private static bool IsInsideObjDirectory(string filePath, string stopAtBoundaryDir)
    {
        var cmp = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var trimmedBoundary = Path.TrimEndingDirectorySeparator(Path.GetFullPath(stopAtBoundaryDir));
        var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        while (!string.IsNullOrEmpty(dir))
        {
            var trimmedDir = Path.TrimEndingDirectorySeparator(dir);
            if (string.Equals(trimmedDir, trimmedBoundary, cmp))
            {
                break;
            }

            if (string.Equals(Path.GetFileName(trimmedDir), "obj", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            dir = Path.GetDirectoryName(trimmedDir);
        }

        return false;
    }

    private static int EvaluateCompiledDllTargetFrameworkMatch(
        string dllPath,
        string searchRoot,
        IReadOnlyList<string> projectTfms)
    {
        if (projectTfms.Count == 0)
        {
            return 1;
        }

        var attrTfm = TryReadAssemblyTargetFrameworkShortName(dllPath);
        if (attrTfm is not null && !MatchesAnyProjectTfm(attrTfm, projectTfms))
        {
            return -1;
        }

        var pathTfm = TryExtractTfmPathSegment(dllPath, searchRoot);
        if (pathTfm is not null && !MatchesAnyProjectTfm(pathTfm, projectTfms))
        {
            return -1;
        }

        return (attrTfm is not null || pathTfm is not null) ? 2 : 1;
    }

    private static bool MatchesAnyProjectTfm(string candidateTfm, IReadOnlyList<string> projectTfms)
    {
        var candidateBase = StripTfmOsSuffix(candidateTfm);
        foreach (var rawProjTfm in projectTfms)
        {
            var projBase = StripTfmOsSuffix(rawProjTfm);
            if (string.Equals(candidateBase, projBase, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string StripTfmOsSuffix(string tfm)
    {
        var trimmed = tfm.Trim();
        var dashIdx = trimmed.IndexOf('-', StringComparison.Ordinal);
        return dashIdx > 0 ? trimmed[..dashIdx] : trimmed;
    }

    private static string? TryExtractTfmPathSegment(string dllPath, string searchRoot)
    {
        var rel = Path.GetRelativePath(searchRoot, Path.GetDirectoryName(dllPath) ?? searchRoot);
        if (string.IsNullOrWhiteSpace(rel) || rel == "." || rel.StartsWith("..", StringComparison.Ordinal))
        {
            return null;
        }

        var segments = rel.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        for (var i = segments.Length - 1; i >= 0; i--)
        {
            var seg = segments[i];
            if (TfmDirectorySegmentRegex().IsMatch(seg))
            {
                return seg;
            }

            // Support MSBuild UseArtifactsOutput combined segments such as 'release_net10.0' or 'debug_netstandard2.1'
            var underscoreIdx = seg.IndexOf('_', StringComparison.Ordinal);
            if (underscoreIdx > 0 && underscoreIdx + 1 < seg.Length)
            {
                var tail = seg[(underscoreIdx + 1)..];
                if (TfmDirectorySegmentRegex().IsMatch(tail))
                {
                    return tail;
                }
            }
        }

        return null;
    }

    private static string? TryReadAssemblyTargetFrameworkShortName(string dllPath)
    {
        try
        {
            using var stream = new FileStream(dllPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var peReader = new PEReader(stream);
            if (!peReader.HasMetadata)
            {
                return null;
            }

            var mr = peReader.GetMetadataReader();
            if (!mr.IsAssembly)
            {
                return null;
            }

            foreach (var attrHandle in mr.GetAssemblyDefinition().GetCustomAttributes())
            {
                var attr = mr.GetCustomAttribute(attrHandle);
                if (!IsTargetFrameworkAttributeCtor(mr, attr.Constructor))
                {
                    continue;
                }

                var blob = mr.GetBlobReader(attr.Value);
                if (blob.RemainingBytes < 3 || blob.ReadUInt16() != 0x0001)
                {
                    continue;
                }

                var frameworkName = blob.ReadSerializedString();
                if (!string.IsNullOrWhiteSpace(frameworkName))
                {
                    return NormalizeTargetFrameworkAttributeName(frameworkName);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException or UnauthorizedAccessException)
        {
            // Ignore unreadable metadata
        }

        return null;
    }

    private static bool IsTargetFrameworkAttributeCtor(MetadataReader mr, EntityHandle ctorHandle)
    {
        string? ns = null;
        string? name = null;

        if (ctorHandle.Kind == HandleKind.MemberReference)
        {
            var parent = mr.GetMemberReference((MemberReferenceHandle)ctorHandle).Parent;
            if (parent.Kind == HandleKind.TypeReference)
            {
                var tr = mr.GetTypeReference((TypeReferenceHandle)parent);
                ns = mr.GetString(tr.Namespace);
                name = mr.GetString(tr.Name);
            }
            else if (parent.Kind == HandleKind.TypeDefinition)
            {
                var td = mr.GetTypeDefinition((TypeDefinitionHandle)parent);
                ns = mr.GetString(td.Namespace);
                name = mr.GetString(td.Name);
            }
        }
        else if (ctorHandle.Kind == HandleKind.MethodDefinition)
        {
            var td = mr.GetTypeDefinition(mr.GetMethodDefinition((MethodDefinitionHandle)ctorHandle).GetDeclaringType());
            ns = mr.GetString(td.Namespace);
            name = mr.GetString(td.Name);
        }

        return string.Equals(ns, "System.Runtime.Versioning", StringComparison.Ordinal) &&
               string.Equals(name, "TargetFrameworkAttribute", StringComparison.Ordinal);
    }

    private static string? NormalizeTargetFrameworkAttributeName(string frameworkName)
    {
        // Examples: ".NETCoreApp,Version=v10.0", ".NETStandard,Version=v2.1", ".NETFramework,Version=v4.7.2"
        var parts = frameworkName.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length < 2)
        {
            return null;
        }

        var id = parts[0];
        var verPart = parts.FirstOrDefault(static p => p.StartsWith("Version=", StringComparison.OrdinalIgnoreCase));
        if (verPart is null)
        {
            return null;
        }

        var ver = verPart["Version=".Length..].Trim().TrimStart('v', 'V');
        if (string.IsNullOrWhiteSpace(ver))
        {
            return null;
        }

        if (id.Equals(".NETCoreApp", StringComparison.OrdinalIgnoreCase))
        {
            var segs = ver.Split('.');
            if (segs.Length >= 2 && int.TryParse(segs[0], out var major))
            {
                return major >= 5 ? $"net{segs[0]}.{segs[1]}" : $"netcoreapp{segs[0]}.{segs[1]}";
            }
        }
        else if (id.Equals(".NETStandard", StringComparison.OrdinalIgnoreCase))
        {
            return $"netstandard{ver}";
        }
        else if (id.Equals(".NETFramework", StringComparison.OrdinalIgnoreCase))
        {
            return "net" + ver.Replace(".", string.Empty, StringComparison.Ordinal);
        }

        return null;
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
