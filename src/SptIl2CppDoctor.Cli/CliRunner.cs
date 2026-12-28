using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using SptIl2CppDoctor.Core.Analysis;
using SptIl2CppDoctor.Core.Formatting;
using SptIl2CppDoctor.Core.Models;

namespace SptIl2CppDoctor.Cli;

public static class CliRunner
{
    private const string AnsiReset = "\u001b[0m";
    private const string AnsiBold = "\u001b[1m";
    private const string AnsiDim = "\u001b[2m";
    private const string AnsiRed = "\u001b[31m";
    private const string AnsiGreen = "\u001b[32m";
    private const string AnsiYellow = "\u001b[33m";
    private const string AnsiCyan = "\u001b[36m";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly HashSet<string> ProtectedOutputExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs",
        ".csproj",
        ".sln",
        ".slnx",
        ".props",
        ".targets",
        ".dll",
        ".exe",
        ".pdb",
        ".db",
        ".bundle",
        ".assets",
    };

    private static readonly HashSet<string> ProtectedOutputFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "nuget.config",
        "global.json",
        "packages.lock.json",
        "directory.build.props",
        "directory.build.targets",
        "directory.packages.props",
    };

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr) =>
        Run(args, stdout, stderr, getEnvironmentVariable: null, workingDirectory: null);

    public static int Run(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        Func<string, string?>? getEnvironmentVariable,
        string? workingDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        var baseDir = string.IsNullOrWhiteSpace(workingDirectory)
            ? Directory.GetCurrentDirectory()
            : Path.GetFullPath(workingDirectory);

        var readEnv = CliOptionsParser.BuildHermeticEnvironmentReader(getEnvironmentVariable);
        var envProtectedDirs = CollectEnvironmentProtectedDirectories(readEnv, baseDir);

        ParsedCliCommand parsed;
        try
        {
            parsed = CliOptionsParser.Parse(args, getEnvironmentVariable);
        }
        catch (CliUsageException ex)
        {
            stderr.WriteLine(ex.Message);
            return 2;
        }

        try
        {
            switch (parsed)
            {
                case HelpCliCommand helpCmd:
                    WriteUsage(stdout, helpCmd.Topic);
                    return 0;

                case VersionCliCommand:
                    stdout.WriteLine(DoctorReport.CurrentToolVersion);
                    return 0;

                case ExplainCliCommand explainCmd:
                    return ExecuteExplain(explainCmd, baseDir, envProtectedDirs, stdout);

                case MapSymbolsCliCommand mapCmd:
                    return ExecuteMapSymbols(mapCmd, baseDir, envProtectedDirs, stdout, stderr);

                case InspectCliCommand inspectCmd:
                    return ExecuteInspect(inspectCmd, baseDir, envProtectedDirs, stdout, stderr);

                case FindCliCommand findCmd:
                    return ExecuteFind(findCmd, baseDir, envProtectedDirs, stdout, stderr);

                case AnalyzeCliCommand analyzeCmd:
                    return ExecuteAnalyze(analyzeCmd, baseDir, envProtectedDirs, stdout, stderr);

                default:
                    stderr.WriteLine("Unsupported CLI command state.");
                    return 2;
            }
        }
        catch (CliUsageException ex)
        {
            stderr.WriteLine(ex.Message);
            return 2;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or BadImageFormatException or UnauthorizedAccessException or NotSupportedException or PathTooLongException ||
                                   (ex is ArgumentException && ex is not ArgumentNullException))
        {
            stderr.WriteLine($"Analysis failed: {ex.Message}");
            return 2;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            stderr.WriteLine(
                $"Unexpected error in spt-il2cpp-doctor v{DoctorReport.CurrentToolVersion} " +
                $"({RuntimeInformation.OSDescription.Trim()} / {RuntimeInformation.ProcessArchitecture}):");
            stderr.WriteLine(ex.ToString());
            stderr.WriteLine("Please report this bug: https://github.com/TerribleTurtle/spt-il2cpp-doctor/issues/new?template=bug-report.yml");
            return 2;
        }
    }

    private static int ExecuteExplain(
        ExplainCliCommand cmd,
        string baseDir,
        IReadOnlyList<(string Path, string Label)> envProtectedDirs,
        TextWriter stdout)
    {
        IReadOnlyList<RuleDescriptor> selectedRules = cmd.RuleId is not null && RuleCatalog.TryGet(cmd.RuleId, out var single)
            ? [single]
            : RuleCatalog.All;

        if (cmd.OutputPath is not null)
        {
            var trimmedOut = cmd.OutputPath.Trim();
            EnsureOutputDoesNotOverlapInput(
                rawOutputPath: trimmedOut,
                optionLabel: "--out",
                baseDir: baseDir,
                targetArg: null,
                isMapSymbolsTarget: false,
                spt5Dir: null,
                spt4Dir: null,
                extraProtectedDirs: envProtectedDirs,
                exampleOutsidePath: GetExampleOutsideOutputPath(cmd.Format));

            var outFull = ResolvePath(trimmedOut, baseDir);
            using var buffer = new StringWriter();
            RenderExplainOutput(selectedRules, cmd.RuleId is not null, cmd.Format, buffer);
            WriteTextFileUtf8NoBom(outFull, buffer.ToString());
            stdout.WriteLine(
                $"Wrote {GetFormatDisplayName(cmd.Format)} rule reference ({selectedRules.Count} rule(s)) to {outFull}");
            return 0;
        }

        RenderExplainOutput(selectedRules, cmd.RuleId is not null, cmd.Format, stdout);
        return 0;
    }

    private static int ExecuteMapSymbols(
        MapSymbolsCliCommand cmd,
        string baseDir,
        IReadOnlyList<(string Path, string Label)> envProtectedDirs,
        TextWriter stdout,
        TextWriter stderr)
    {
        var spt4Full = ResolvePath(cmd.Spt4Dir, baseDir);
        var spt5Full = ResolvePath(cmd.Spt5Dir, baseDir);

        if (cmd.OutputPath is not null)
        {
            EnsureOutputDoesNotOverlapInput(
                rawOutputPath: cmd.OutputPath,
                optionLabel: "--out",
                baseDir: baseDir,
                targetArg: cmd.Target,
                isMapSymbolsTarget: true,
                spt5Dir: spt5Full,
                spt4Dir: spt4Full,
                extraProtectedDirs: envProtectedDirs,
                exampleOutsidePath: GetExampleOutsideOutputPath(cmd.Format));
        }

        if (!Directory.Exists(spt4Full))
        {
            stderr.WriteLine($"Specified --spt4-dir does not exist: '{cmd.Spt4Dir}'.");
            return 2;
        }

        if (!Directory.Exists(spt5Full))
        {
            stderr.WriteLine($"Specified --spt-dir does not exist: '{cmd.Spt5Dir}'.");
            return 2;
        }

        var candidateTargetPath = ResolvePath(cmd.Target, baseDir);
        var isPathTarget = (File.Exists(candidateTargetPath) &&
                            candidateTargetPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) ||
                           Directory.Exists(candidateTargetPath);
        var effectiveQuery = isPathTarget
            ? candidateTargetPath
            : cmd.Target;

        var symReport = SymbolAnchorMapper.Map(effectiveQuery, spt4Full, spt5Full);
        var mapWorkspaceRoot = isPathTarget
            ? (Directory.Exists(candidateTargetPath)
                ? candidateTargetPath
                : Path.GetDirectoryName(candidateTargetPath) ?? baseDir)
            : baseDir;
        var redactor = cmd.RedactPaths
            ? PathRedactor.Create(sptDir: spt5Full, spt4Dir: spt4Full, workspaceRoot: mapWorkspaceRoot)
            : null;

        if (cmd.OutputPath is not null)
        {
            var outFull = ResolvePath(cmd.OutputPath.Trim(), baseDir);
            using var buffer = new StringWriter();
            ReportFormatter.Format(symReport, cmd.Format, buffer, redactor);
            WriteTextFileUtf8NoBom(outFull, buffer.ToString());
            stdout.WriteLine(
                $"Wrote {GetFormatDisplayName(cmd.Format)} symbol-mapping report ({symReport.TotalEntries} symbol(s)) to {outFull}");
            return 0;
        }

        ReportFormatter.Format(symReport, cmd.Format, stdout, redactor);
        return 0;
    }

    private static int ExecuteInspect(
        InspectCliCommand cmd,
        string baseDir,
        IReadOnlyList<(string Path, string Label)> envProtectedDirs,
        TextWriter stdout,
        TextWriter stderr)
    {
        var spt5Full = ResolvePath(cmd.Spt5Dir, baseDir);

        if (cmd.OutputPath is not null)
        {
            EnsureOutputDoesNotOverlapInput(
                rawOutputPath: cmd.OutputPath,
                optionLabel: "--out",
                baseDir: baseDir,
                targetArg: null,
                isMapSymbolsTarget: false,
                spt5Dir: spt5Full,
                spt4Dir: null,
                extraProtectedDirs: envProtectedDirs,
                exampleOutsidePath: GetExampleOutsideOutputPath(cmd.Format));
        }

        if (!Directory.Exists(spt5Full))
        {
            stderr.WriteLine($"Specified --spt-dir does not exist: '{cmd.Spt5Dir}'.");
            return 2;
        }

        var inspectReport = InteropInspector.Inspect(
            cmd.Target,
            spt5Full,
            limit: cmd.Limit,
            includeFieldAccessors: cmd.IncludeFieldAccessors,
            includeMembers: cmd.IncludeMembers,
            filter: cmd.Filter,
            patchableOnly: cmd.PatchableOnly,
            callerDepth: cmd.CallerDepth);
        var redactor = cmd.RedactPaths
            ? PathRedactor.Create(sptDir: spt5Full, workspaceRoot: baseDir)
            : null;

        if (cmd.OutputPath is not null)
        {
            var outFull = ResolvePath(cmd.OutputPath.Trim(), baseDir);
            using var buffer = new StringWriter();
            ReportFormatter.Format(inspectReport, cmd.Format, buffer, redactor);
            WriteTextFileUtf8NoBom(outFull, buffer.ToString());
            stdout.WriteLine(
                $"Wrote {GetFormatDisplayName(cmd.Format)} inspect report ({inspectReport.ReturnedMethods}/{inspectReport.TotalMethods} method(s)) to {outFull}");
            return 0;
        }

        ReportFormatter.Format(inspectReport, cmd.Format, stdout, redactor);
        return 0;
    }

    private static int ExecuteFind(
        FindCliCommand cmd,
        string baseDir,
        IReadOnlyList<(string Path, string Label)> envProtectedDirs,
        TextWriter stdout,
        TextWriter stderr)
    {
        var spt5Full = ResolvePath(cmd.Spt5Dir, baseDir);

        if (cmd.OutputPath is not null)
        {
            EnsureOutputDoesNotOverlapInput(
                rawOutputPath: cmd.OutputPath,
                optionLabel: "--out",
                baseDir: baseDir,
                targetArg: null,
                isMapSymbolsTarget: false,
                spt5Dir: spt5Full,
                spt4Dir: null,
                extraProtectedDirs: envProtectedDirs,
                exampleOutsidePath: GetExampleOutsideOutputPath(cmd.Format));
        }

        if (!Directory.Exists(spt5Full))
        {
            stderr.WriteLine($"Specified --spt-dir does not exist: '{cmd.Spt5Dir}'.");
            return 2;
        }

        var findReport = cmd.Rva is not null
            ? InteropFinder.FindByRva(cmd.Rva, spt5Full, limit: cmd.Limit)
            : InteropFinder.FindTypes(cmd.Query!, spt5Full, limit: cmd.Limit);
        var redactor = cmd.RedactPaths
            ? PathRedactor.Create(sptDir: spt5Full, workspaceRoot: baseDir)
            : null;

        if (cmd.OutputPath is not null)
        {
            var outFull = ResolvePath(cmd.OutputPath.Trim(), baseDir);
            using var buffer = new StringWriter();
            FindReportRenderer.Render(findReport, cmd.Format, buffer, redactor: redactor);
            WriteTextFileUtf8NoBom(outFull, buffer.ToString());
            stdout.WriteLine(
                $"Wrote {GetFormatDisplayName(cmd.Format)} find report ({findReport.ReturnedMatches}/{findReport.TotalMatches} match(es)) to {outFull}");
            return 0;
        }

        FindReportRenderer.Render(findReport, cmd.Format, stdout, redactor: redactor);
        return 0;
    }

    private static int ExecuteAnalyze(
        AnalyzeCliCommand cmd,
        string baseDir,
        IReadOnlyList<(string Path, string Label)> envProtectedDirs,
        TextWriter stdout,
        TextWriter stderr)
    {
        var targetFull = ResolvePath(cmd.Target, baseDir);
        var spt5Full = cmd.Spt5Dir is not null ? ResolvePath(cmd.Spt5Dir, baseDir) : null;
        var spt4Full = cmd.Spt4Dir is not null ? ResolvePath(cmd.Spt4Dir, baseDir) : null;
        var baselineFull = cmd.BaselinePath is not null ? ResolvePath(cmd.BaselinePath.Trim(), baseDir) : null;

        if (cmd.OutputPath is not null && cmd.SarifPath is not null)
        {
            EnsureDistinctOutputPaths(cmd.OutputPath, cmd.SarifPath, baseDir);
        }

        if (cmd.BaselinePath is not null && cmd.OutputPath is not null)
        {
            EnsureOutputDoesNotOverlapBaseline(cmd.OutputPath, "--out", cmd.BaselinePath, baseDir);
        }

        if (cmd.BaselinePath is not null && cmd.SarifPath is not null)
        {
            EnsureOutputDoesNotOverlapBaseline(cmd.SarifPath, "--sarif", cmd.BaselinePath, baseDir);
        }

        if (cmd.OutputPath is not null)
        {
            EnsureOutputDoesNotOverlapInput(
                rawOutputPath: cmd.OutputPath,
                optionLabel: "--out",
                baseDir: baseDir,
                targetArg: targetFull,
                isMapSymbolsTarget: false,
                spt5Dir: spt5Full,
                spt4Dir: spt4Full,
                extraProtectedDirs: envProtectedDirs,
                exampleOutsidePath: GetExampleOutsideOutputPath(cmd.Format));
        }

        if (cmd.SarifPath is not null)
        {
            EnsureOutputDoesNotOverlapInput(
                rawOutputPath: cmd.SarifPath,
                optionLabel: "--sarif",
                baseDir: baseDir,
                targetArg: targetFull,
                isMapSymbolsTarget: false,
                spt5Dir: spt5Full,
                spt4Dir: spt4Full,
                extraProtectedDirs: envProtectedDirs,
                exampleOutsidePath: GetExampleOutsideOutputPath(ReportFormat.Sarif));
        }

        if (spt5Full is not null && !Directory.Exists(spt5Full))
        {
            stderr.WriteLine($"Specified --spt-dir does not exist: '{cmd.Spt5Dir}'.");
            return 2;
        }

        if (cmd.IsExplicitSpt4Dir && spt4Full is not null && !Directory.Exists(spt4Full))
        {
            stderr.WriteLine($"Specified --spt4-dir does not exist: '{cmd.Spt4Dir}'.");
            return 2;
        }

        // Keep explicit --spt4-dir fail-fast above; ignore stale implicit $env:SPT4_DIR paths so they never abort scans on numbered misses.
        var effectiveSpt4Full = spt4Full is not null && Directory.Exists(spt4Full)
            ? spt4Full
            : null;

        BaselineSnapshot? baselineSnapshot = null;
        if (baselineFull is not null)
        {
            try
            {
                baselineSnapshot = BaselineFilter.LoadFromFile(baselineFull);
            }
            catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException or IOException or UnauthorizedAccessException)
            {
                throw new CliUsageException(ex.Message);
            }
        }

        DoctorReport rawReport;
        switch (cmd.CommandName)
        {
            case "check-patches":
            case "diff-api":
            {
                if (!TryResolveTargetDlls(targetFull, cmd.Target, out var dllPaths, out var targetError))
                {
                    stderr.WriteLine(targetError);
                    return 2;
                }

                rawReport = cmd.CommandName == "check-patches"
                    ? PatchSafetyAnalyzer.Analyze(dllPaths, spt5Full, effectiveSpt4Full)
                    : BinaryApiDiffer.Analyze(dllPaths, spt5Full!, effectiveSpt4Full);
                break;
            }

            case "check-project":
                rawReport = ProjectHealthAnalyzer.Analyze(targetFull, spt5Full);
                break;

            case "scan":
            default:
                rawReport = UnifiedEngineScanner.Scan(targetFull, spt5Full, effectiveSpt4Full);
                break;
        }

        if (effectiveSpt4Full is not null)
        {
            rawReport = rawReport.WithSpt4EnrichmentActive(true);
        }

        if (baselineSnapshot is not null)
        {
            rawReport = BaselineFilter.Apply(rawReport, baselineSnapshot);
        }

        var report = rawReport.Slice(cmd.Certainties, cmd.RuleIds, cmd.Limit, cmd.ExcludeRuleIds);
        var workspaceRoot = Directory.Exists(targetFull)
            ? targetFull
            : Path.GetDirectoryName(targetFull) ?? baseDir;
        var redactor = cmd.RedactPaths
            ? PathRedactor.Create(sptDir: spt5Full, spt4Dir: effectiveSpt4Full, workspaceRoot: workspaceRoot)
            : null;

        string? writtenSarifPath = null;
        if (cmd.SarifPath is not null)
        {
            writtenSarifPath = ResolvePath(cmd.SarifPath.Trim(), baseDir);
            WriteReportFileUtf8NoBom(report, ReportFormat.Sarif, cmd.Full, writtenSarifPath, redactor);
        }

        if (cmd.OutputPath is not null)
        {
            var writtenOutPath = ResolvePath(cmd.OutputPath.Trim(), baseDir);
            WriteReportFileUtf8NoBom(report, cmd.Format, cmd.Full, writtenOutPath, redactor);

            stdout.WriteLine(
                $"Wrote {GetFormatDisplayName(cmd.Format)} report ({report.ReturnedDiagnostics}/{report.TotalDiagnostics} diagnostic(s)) to {writtenOutPath}");
            if (writtenSarifPath is not null)
            {
                stdout.WriteLine(
                    $"Wrote SARIF 2.1.0 report ({report.ReturnedDiagnostics}/{report.TotalDiagnostics} diagnostic(s)) to {writtenSarifPath}");
            }

            var (status, next) = report.GetStatusAndNextSummary();
            stdout.WriteLine($"Status: {status}");
            stdout.WriteLine($"Next: {next}");
        }
        else
        {
            FormatDoctorReport(report, cmd.Format, cmd.Full, stdout, redactor);
        }

        return report.BreachesThreshold(cmd.FailOn) ? 1 : 0;
    }

    internal static void EnsureDistinctOutputPaths(string rawOutputPath, string rawSarifPath, string baseDir)
    {
        var cmp = GetPlatformPathComparison();
        var trimmedOut = rawOutputPath.Trim();
        var trimmedSarif = rawSarifPath.Trim();
        var fullOut = TrimNonRootTrailingSeparator(ResolvePath(trimmedOut, baseDir));
        var fullSarif = TrimNonRootTrailingSeparator(ResolvePath(trimmedSarif, baseDir));
        var canonOut = TrimNonRootTrailingSeparator(ResolveCanonicalPath(trimmedOut, baseDir));
        var canonSarif = TrimNonRootTrailingSeparator(ResolveCanonicalPath(trimmedSarif, baseDir));

        if (string.Equals(fullOut, fullSarif, cmp) || string.Equals(canonOut, canonSarif, cmp))
        {
            throw new CliUsageException(
                $"Options '--out' ('{rawOutputPath}') and '--sarif' ('{rawSarifPath}') must point to distinct report files.");
        }
    }

    private static void EnsureOutputDoesNotOverlapBaseline(
        string rawOutputPath,
        string optionLabel,
        string rawBaselinePath,
        string baseDir)
    {
        var cmp = GetPlatformPathComparison();
        var trimmedOut = rawOutputPath.Trim();
        var trimmedBaseline = rawBaselinePath.Trim();
        var fullOut = TrimNonRootTrailingSeparator(ResolvePath(trimmedOut, baseDir));
        var fullBaseline = TrimNonRootTrailingSeparator(ResolvePath(trimmedBaseline, baseDir));
        var canonOut = TrimNonRootTrailingSeparator(ResolveCanonicalPath(trimmedOut, baseDir));
        var canonBaseline = TrimNonRootTrailingSeparator(ResolveCanonicalPath(trimmedBaseline, baseDir));

        if (string.Equals(fullOut, fullBaseline, cmp) || string.Equals(canonOut, canonBaseline, cmp))
        {
            throw new CliUsageException(
                $"Refusing to overwrite '--baseline' ('{rawBaselinePath}') via '{optionLabel}' ('{rawOutputPath}').");
        }
    }

    private static List<(string Path, string Label)> CollectEnvironmentProtectedDirectories(
        Func<string, string?> readEnv,
        string baseDir)
    {
        var list = new List<(string Path, string Label)>(3);
        foreach (var (envName, label) in new[]
                 {
                     ("SPT_DIR", "$env:SPT_DIR"),
                     ("SPT5_DIR", "$env:SPT5_DIR"),
                     ("SPT4_DIR", "$env:SPT4_DIR"),
                 })
        {
            var val = readEnv(envName);
            if (string.IsNullOrWhiteSpace(val))
            {
                continue;
            }

            try
            {
                list.Add((ResolvePath(val, baseDir), label));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // Invalid unconsumed env path cannot match a valid output path.
            }
        }

        return list;
    }

    internal static void EnsureOutputDoesNotOverlapInput(
        string rawOutputPath,
        string optionLabel,
        string baseDir,
        string? targetArg,
        bool isMapSymbolsTarget,
        string? spt5Dir,
        string? spt4Dir,
        IReadOnlyList<(string Path, string Label)>? extraProtectedDirs = null,
        string exampleOutsidePath = "../report.txt")
    {
        if (string.IsNullOrWhiteSpace(rawOutputPath))
        {
            throw new CliUsageException($"Option '{optionLabel}' requires a non-empty file path.");
        }

        var trimmed = rawOutputPath.Trim();
        if (HasAlternateDataStreamColon(trimmed))
        {
            throw new CliUsageException(
                $"Refusing to write '{optionLabel}' to Alternate Data Stream or invalid colon path '{rawOutputPath}'.");
        }

        if (EndsWithDirectorySeparatorOrDotSegment(trimmed))
        {
            throw new CliUsageException(
                $"Output path '{rawOutputPath}' for '{optionLabel}' must name a file, not a directory.");
        }

        string fullOutputPath;
        string canonicalOutputPath;
        try
        {
            fullOutputPath = ResolvePath(trimmed, baseDir);
            canonicalOutputPath = ResolveCanonicalPath(trimmed, baseDir);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new CliUsageException($"Invalid output path '{rawOutputPath}' for '{optionLabel}': {ex.Message}");
        }

        var leafFileName = Path.GetFileName(fullOutputPath);
        var canonLeafFileName = Path.GetFileName(canonicalOutputPath);
        if (string.IsNullOrWhiteSpace(leafFileName) ||
            string.IsNullOrWhiteSpace(canonLeafFileName) ||
            Directory.Exists(fullOutputPath) ||
            Directory.Exists(canonicalOutputPath))
        {
            throw new CliUsageException(
                $"Output path '{rawOutputPath}' for '{optionLabel}' resolves to a directory; specify a report file path.");
        }

        if (IsProtectedModOrGameArtifactPath(fullOutputPath) ||
            IsProtectedModOrGameArtifactPath(canonicalOutputPath))
        {
            throw new CliUsageException(
                $"Refusing to write '{optionLabel}' to protected source, manifest, or binary path '{rawOutputPath}'.");
        }

        Func<string?> resolveSafeExample = () => ResolveSafeExampleOutsidePath(
            exampleOutsidePath,
            baseDir,
            targetArg,
            isMapSymbolsTarget,
            spt5Dir,
            spt4Dir,
            extraProtectedDirs);

        if (!string.IsNullOrWhiteSpace(spt5Dir))
        {
            EnsureNotInsideProtectedDirectory(rawOutputPath, optionLabel, fullOutputPath, canonicalOutputPath, spt5Dir, baseDir, "--spt-dir", resolveSafeExample);
        }

        if (!string.IsNullOrWhiteSpace(spt4Dir))
        {
            EnsureNotInsideProtectedDirectory(rawOutputPath, optionLabel, fullOutputPath, canonicalOutputPath, spt4Dir, baseDir, "--spt4-dir", resolveSafeExample);
        }

        if (extraProtectedDirs is not null)
        {
            foreach (var (extraPath, extraLabel) in extraProtectedDirs)
            {
                if (!string.IsNullOrWhiteSpace(extraPath))
                {
                    EnsureNotInsideProtectedDirectory(rawOutputPath, optionLabel, fullOutputPath, canonicalOutputPath, extraPath, baseDir, extraLabel, resolveSafeExample);
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(targetArg))
        {
            ValidateAgainstTargetBoundary(
                rawOutputPath,
                optionLabel,
                fullOutputPath,
                canonicalOutputPath,
                targetArg,
                isMapSymbolsTarget,
                baseDir,
                resolveSafeExample);
        }
    }

    private static string GetExampleOutsideOutputPath(ReportFormat format) =>
        format switch
        {
            ReportFormat.Sarif => "../report.sarif",
            ReportFormat.Json => "../report.json",
            ReportFormat.Markdown => "../report.md",
            _ => "../report.txt",
        };

    private static string? ResolveSafeExampleOutsidePath(
        string? exampleOutsidePath,
        string baseDir,
        string? targetArg,
        bool isMapSymbolsTarget,
        string? spt5Dir,
        string? spt4Dir,
        IReadOnlyList<(string Path, string Label)>? extraProtectedDirs)
    {
        if (string.IsNullOrWhiteSpace(exampleOutsidePath))
        {
            return null;
        }

        string fullExample;
        string canonicalExample;
        try
        {
            fullExample = ResolvePath(exampleOutsidePath, baseDir);
            canonicalExample = ResolveCanonicalPath(exampleOutsidePath, baseDir);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or CliUsageException)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(spt5Dir) &&
            IsPathInsideProtectedDirectory(fullExample, canonicalExample, spt5Dir, baseDir))
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(spt4Dir) &&
            IsPathInsideProtectedDirectory(fullExample, canonicalExample, spt4Dir, baseDir))
        {
            return null;
        }

        if (extraProtectedDirs is not null)
        {
            foreach (var (extraPath, _) in extraProtectedDirs)
            {
                if (!string.IsNullOrWhiteSpace(extraPath) &&
                    IsPathInsideProtectedDirectory(fullExample, canonicalExample, extraPath, baseDir))
                {
                    return null;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(targetArg))
        {
            string fullTarget;
            string canonicalTarget;
            try
            {
                fullTarget = ResolvePath(targetArg, baseDir);
                canonicalTarget = ResolveCanonicalPath(targetArg, baseDir);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or CliUsageException)
            {
                return isMapSymbolsTarget ? exampleOutsidePath : null;
            }

            if (!(isMapSymbolsTarget &&
                  !File.Exists(fullTarget) &&
                  !Directory.Exists(fullTarget) &&
                  !targetArg.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
            {
                var cmp = GetPlatformPathComparison();
                var normExampleFull = TrimNonRootTrailingSeparator(fullExample);
                var normExampleCanon = TrimNonRootTrailingSeparator(canonicalExample);
                var normTargetFull = TrimNonRootTrailingSeparator(fullTarget);
                var normTargetCanon = TrimNonRootTrailingSeparator(canonicalTarget);

                if (string.Equals(normExampleFull, normTargetFull, cmp) ||
                    string.Equals(normExampleCanon, normTargetCanon, cmp))
                {
                    return null;
                }

                if (File.Exists(fullTarget) || File.Exists(canonicalTarget))
                {
                    if (IsProjectOrSolutionManifestPath(fullTarget) || IsProjectOrSolutionManifestPath(canonicalTarget))
                    {
                        var manifestDir = Path.GetDirectoryName(fullTarget);
                        if (!string.IsNullOrWhiteSpace(manifestDir) &&
                            IsPathInsideProtectedDirectory(fullExample, canonicalExample, manifestDir, baseDir))
                        {
                            return null;
                        }

                        var canonicalManifestDir = Path.GetDirectoryName(canonicalTarget);
                        if (!string.IsNullOrWhiteSpace(canonicalManifestDir) &&
                            !string.Equals(canonicalManifestDir, manifestDir, cmp) &&
                            IsPathInsideProtectedDirectory(fullExample, canonicalExample, canonicalManifestDir, baseDir))
                        {
                            return null;
                        }
                    }
                }
                else if (IsPathInsideProtectedDirectory(fullExample, canonicalExample, fullTarget, baseDir))
                {
                    return null;
                }
            }
        }

        return exampleOutsidePath;
    }

    private static void ValidateAgainstTargetBoundary(
        string rawOutputPath,
        string optionLabel,
        string fullOutputPath,
        string canonicalOutputPath,
        string targetArg,
        bool isMapSymbolsTarget,
        string baseDir,
        Func<string?> resolveSafeExampleOutsidePath)
    {
        string fullTarget;
        string canonicalTarget;
        try
        {
            fullTarget = ResolvePath(targetArg, baseDir);
            canonicalTarget = ResolveCanonicalPath(targetArg, baseDir);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            if (isMapSymbolsTarget)
            {
                return;
            }

            throw new CliUsageException($"Invalid target path '{targetArg}': {ex.Message}");
        }

        if (isMapSymbolsTarget &&
            !File.Exists(fullTarget) &&
            !Directory.Exists(fullTarget) &&
            !targetArg.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var cmp = GetPlatformPathComparison();
        var normOutFull = TrimNonRootTrailingSeparator(fullOutputPath);
        var normOutCanon = TrimNonRootTrailingSeparator(canonicalOutputPath);
        var normTargetFull = TrimNonRootTrailingSeparator(fullTarget);
        var normTargetCanon = TrimNonRootTrailingSeparator(canonicalTarget);

        if (string.Equals(normOutFull, normTargetFull, cmp) ||
            string.Equals(normOutCanon, normTargetCanon, cmp))
        {
            throw new CliUsageException(
                $"Refusing to overwrite input target '{targetArg}' via '{optionLabel}' ('{rawOutputPath}').");
        }

        if (File.Exists(fullTarget) || File.Exists(canonicalTarget))
        {
            if (IsProjectOrSolutionManifestPath(fullTarget) || IsProjectOrSolutionManifestPath(canonicalTarget))
            {
                var manifestDir = Path.GetDirectoryName(fullTarget);
                if (!string.IsNullOrWhiteSpace(manifestDir))
                {
                    EnsureNotInsideProtectedDirectory(
                        rawOutputPath,
                        optionLabel,
                        fullOutputPath,
                        canonicalOutputPath,
                        manifestDir,
                        baseDir,
                        "scanned project directory",
                        resolveSafeExampleOutsidePath);
                }

                var canonicalManifestDir = Path.GetDirectoryName(canonicalTarget);
                if (!string.IsNullOrWhiteSpace(canonicalManifestDir) &&
                    !string.Equals(canonicalManifestDir, manifestDir, cmp))
                {
                    EnsureNotInsideProtectedDirectory(
                        rawOutputPath,
                        optionLabel,
                        fullOutputPath,
                        canonicalOutputPath,
                        canonicalManifestDir,
                        baseDir,
                        "scanned project directory",
                        resolveSafeExampleOutsidePath);
                }
            }

            return;
        }

        // Directory target (or non-existent directory-like target path): forbid writing anywhere inside target tree.
        EnsureNotInsideProtectedDirectory(
            rawOutputPath,
            optionLabel,
            fullOutputPath,
            canonicalOutputPath,
            fullTarget,
            baseDir,
            "input target directory",
            resolveSafeExampleOutsidePath);
    }

    private static bool IsPathInsideProtectedDirectory(
        string fullCandidatePath,
        string canonicalCandidatePath,
        string protectedDirRaw,
        string baseDir)
    {
        var fullProtected = ResolvePath(protectedDirRaw, baseDir);
        var canonicalProtected = ResolveCanonicalPath(protectedDirRaw, baseDir);

        return IsSameOrChildPath(fullCandidatePath, fullProtected) ||
               IsSameOrChildPath(canonicalCandidatePath, canonicalProtected) ||
               IsSameOrChildPath(canonicalCandidatePath, fullProtected) ||
               IsSameOrChildPath(fullCandidatePath, canonicalProtected);
    }

    private static void EnsureNotInsideProtectedDirectory(
        string rawOutputPath,
        string optionLabel,
        string fullOutputPath,
        string canonicalOutputPath,
        string protectedDirRaw,
        string baseDir,
        string boundaryDescription,
        Func<string?> resolveSafeExampleOutsidePath)
    {
        if (IsPathInsideProtectedDirectory(fullOutputPath, canonicalOutputPath, protectedDirRaw, baseDir))
        {
            var safeExample = resolveSafeExampleOutsidePath();
            var hintSuffix = safeExample is not null
                ? $", e.g. '{safeExample}'"
                : string.Empty;
            throw new CliUsageException(
                $"Refusing to write '{optionLabel}' ('{rawOutputPath}') inside {boundaryDescription} '{protectedDirRaw}' " +
                $"(CLI is read-only on mod and game folders; write outside instead{hintSuffix}).");
        }
    }

    private static bool IsSameOrChildPath(string candidatePath, string directoryPath)
    {
        var cmp = GetPlatformPathComparison();
        var normCandidate = TrimNonRootTrailingSeparator(candidatePath);
        var normDir = TrimNonRootTrailingSeparator(directoryPath);

        if (string.Equals(normCandidate, normDir, cmp))
        {
            return true;
        }

        var dirWithSep = Path.EndsInDirectorySeparator(normDir)
            ? normDir
            : normDir + Path.DirectorySeparatorChar;

        return normCandidate.StartsWith(dirWithSep, cmp);
    }

    private static string ResolveCanonicalPath(string rawPath, string baseDir)
    {
        var full = ResolvePath(rawPath, baseDir);
        const int maxReparseHops = 16;

        for (var hop = 0; hop < maxReparseHops; hop++)
        {
            var tailSegments = new Stack<string>();
            var current = full;

            while (!string.IsNullOrEmpty(current) && !PathNodeExistsOrIsReparseLink(current))
            {
                var leaf = Path.GetFileName(current);
                var parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.Ordinal))
                {
                    break;
                }

                if (!string.IsNullOrEmpty(leaf))
                {
                    tailSegments.Push(leaf);
                }

                current = parent;
            }

            if (string.IsNullOrEmpty(current) || !PathNodeExistsOrIsReparseLink(current))
            {
                return full;
            }

            // Walk existing ancestors (including dangling symlinks) from root downward so parent junctions and leaf links are resolved.
            var existingChain = new Stack<string>();
            var probe = current;
            var root = Path.GetPathRoot(probe) ?? string.Empty;
            while (!string.IsNullOrEmpty(probe) && !string.Equals(probe, root, GetPlatformPathComparison()))
            {
                var name = Path.GetFileName(TrimNonRootTrailingSeparator(probe));
                if (!string.IsNullOrEmpty(name))
                {
                    existingChain.Push(name);
                }

                var parent = Path.GetDirectoryName(TrimNonRootTrailingSeparator(probe));
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, probe, StringComparison.Ordinal))
                {
                    break;
                }

                probe = parent;
            }

            var rebuilt = string.IsNullOrEmpty(root) ? current : root;
            var redirected = false;
            while (existingChain.Count > 0)
            {
                rebuilt = Path.Combine(rebuilt, existingChain.Pop());
                if (TryResolveReparseNodeTarget(rebuilt, baseDir, out var resolvedTarget))
                {
                    rebuilt = resolvedTarget;
                    redirected = true;
                }
            }

            while (tailSegments.Count > 0)
            {
                rebuilt = Path.Combine(rebuilt, tailSegments.Pop());
            }

            var nextFull = Path.GetFullPath(rebuilt);
            if (!redirected || string.Equals(nextFull, full, GetPlatformPathComparison()))
            {
                return nextFull;
            }

            full = nextFull;
        }

        throw new CliUsageException($"Symbolic link cycle or excessive reparse depth detected while resolving '{rawPath}'.");
    }

    private static bool PathNodeExistsOrIsReparseLink(string path) =>
        File.Exists(path) || Directory.Exists(path) || TryGetRawLinkTarget(path, out _, out _);

    private static bool TryGetRawLinkTarget(string path, out FileSystemInfo? info, out string? rawLinkTarget)
    {
        info = null;
        rawLinkTarget = null;
        try
        {
            var fi = new FileInfo(path);
            if (fi.LinkTarget is { } fileTarget)
            {
                info = fi;
                rawLinkTarget = fileTarget;
                return true;
            }

            var di = new DirectoryInfo(path);
            if (di.LinkTarget is { } dirTarget)
            {
                info = di;
                rawLinkTarget = dirTarget;
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Ignore unreadable metadata and fall back to normal path checks.
        }

        return false;
    }

    private static bool TryResolveReparseNodeTarget(string nodePath, string fallbackBaseDir, out string resolvedFullPath)
    {
        resolvedFullPath = string.Empty;
        if (!TryGetRawLinkTarget(nodePath, out var fsi, out var rawTarget) ||
            fsi is null ||
            string.IsNullOrWhiteSpace(rawTarget))
        {
            return false;
        }

        try
        {
            if (fsi.ResolveLinkTarget(returnFinalTarget: false) is { } singleHopInfo)
            {
                resolvedFullPath = Path.GetFullPath(StripWin32DevicePrefix(singleHopInfo.FullName));
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Dangling target or cross-volume link where OS cannot open target handle; resolve rawLinkTarget lexically below.
        }

        var cleanedRaw = StripWin32DevicePrefix(rawTarget);
        var linkParentDir = Path.GetDirectoryName(TrimNonRootTrailingSeparator(nodePath)) ?? fallbackBaseDir;
        resolvedFullPath = Path.IsPathRooted(cleanedRaw)
            ? Path.GetFullPath(cleanedRaw)
            : Path.GetFullPath(cleanedRaw, linkParentDir);
        return true;
    }

    private static string StripWin32DevicePrefix(string path)
    {
        if (path.StartsWith(@"\??\UNC\", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            return @"\\" + path[8..];
        }

        if (path.StartsWith(@"\??\", StringComparison.Ordinal) ||
            path.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return path[4..];
        }

        return path;
    }

    private static string ResolvePath(string rawPath, string baseDir) =>
        Path.GetFullPath(rawPath, baseDir);

    private static string TrimNonRootTrailingSeparator(string fullPath)
    {
        var root = Path.GetPathRoot(fullPath);
        if (!string.IsNullOrEmpty(root) && string.Equals(fullPath, root, GetPlatformPathComparison()))
        {
            return fullPath;
        }

        return Path.TrimEndingDirectorySeparator(fullPath);
    }

    private static StringComparison GetPlatformPathComparison() =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private static bool HasAlternateDataStreamColon(string trimmedPath)
    {
        var firstColon = trimmedPath.IndexOf(':', StringComparison.Ordinal);
        if (firstColon < 0)
        {
            return false;
        }

        if (firstColon != 1 || !char.IsAsciiLetter(trimmedPath[0]))
        {
            return true;
        }

        return trimmedPath.IndexOf(':', 2) >= 0;
    }

    private static bool EndsWithDirectorySeparatorOrDotSegment(string trimmedPath)
    {
        if (trimmedPath.EndsWith('/') || trimmedPath.EndsWith('\\'))
        {
            return true;
        }

        if (trimmedPath is "." or "..")
        {
            return true;
        }

        return trimmedPath.EndsWith("/.", StringComparison.Ordinal) ||
               trimmedPath.EndsWith("\\.", StringComparison.Ordinal) ||
               trimmedPath.EndsWith("/..", StringComparison.Ordinal) ||
               trimmedPath.EndsWith("\\..", StringComparison.Ordinal);
    }

    private static bool IsProtectedModOrGameArtifactPath(string filePath)
    {
        var fileName = Path.GetFileName(filePath);
        if (ProtectedOutputFileNames.Contains(fileName))
        {
            return true;
        }

        var ext = Path.GetExtension(fileName);
        return !string.IsNullOrEmpty(ext) && ProtectedOutputExtensions.Contains(ext);
    }

    private static bool IsProjectOrSolutionManifestPath(string filePath)
    {
        var ext = Path.GetExtension(filePath);
        return ext.Equals(".csproj", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".sln", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".slnx", StringComparison.OrdinalIgnoreCase);
    }

    private static void WriteReportFileUtf8NoBom(
        DoctorReport report,
        ReportFormat format,
        bool full,
        string fullOutputPath,
        PathRedactor? redactor = null)
    {
        using var buffer = new StringWriter();
        FormatDoctorReport(report, format, full, buffer, redactor);
        WriteTextFileUtf8NoBom(fullOutputPath, buffer.ToString());
    }

    private static void FormatDoctorReport(
        DoctorReport report,
        ReportFormat format,
        bool full,
        TextWriter destination,
        PathRedactor? redactor = null)
    {
        ReportFormatter.Format(report, format, destination, full: full, redactor: redactor);
    }

    private static void WriteTextFileUtf8NoBom(string fullOutputPath, string content)
    {
        var parentDir = Path.GetDirectoryName(fullOutputPath);
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        File.WriteAllText(fullOutputPath, content, Utf8NoBom);
    }

    private static string GetFormatDisplayName(ReportFormat format) =>
        format switch
        {
            ReportFormat.Markdown => "Markdown",
            ReportFormat.Json => "JSON",
            ReportFormat.Sarif => "SARIF 2.1.0",
            _ => "Text",
        };

    private static bool TryResolveTargetDlls(
        string resolvedTargetPath,
        string displayTargetPath,
        out IReadOnlyList<string> dllPaths,
        out string? error)
    {
        if (File.Exists(resolvedTargetPath))
        {
            if (!resolvedTargetPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                dllPaths = [];
                error = $"Target file '{displayTargetPath}' is not a .dll assembly.";
                return false;
            }

            dllPaths = [resolvedTargetPath];
            error = null;
            return true;
        }

        if (Directory.Exists(resolvedTargetPath))
        {
            var (allFound, skippedCore, skippedCoreDir) = UnifiedEngineScanner.EnumerateDeployedDirectoryDllsPartitioned(resolvedTargetPath);

            if (allFound.Length == 0)
            {
                dllPaths = [];
                error = skippedCore.Length > 0 && skippedCoreDir is not null
                    ? $"Directory '{displayTargetPath}' contains zero mod .dll files outside skipped core directory '{skippedCoreDir}' ({skippedCore.Length} core .dll(s)); pass that folder directly to inspect SPTushonka core modules."
                    : $"Directory '{displayTargetPath}' contains zero .dll files.";
                return false;
            }

            var managedFound = allFound
                .Where(UnifiedEngineScanner.HasEcma335Metadata)
                .ToArray();

            if (managedFound.Length == 0)
            {
                dllPaths = [];
                error = $"Directory '{displayTargetPath}' contains {allFound.Length} native/non-ECMA-335 or corrupt .dll file(s) and zero managed .NET assemblies.";
                return false;
            }

            dllPaths = managedFound;
            error = null;
            return true;
        }

        dllPaths = [];
        error = $"Target path does not exist: '{displayTargetPath}'.";
        return false;
    }

    internal static void RenderExplainOutput(
        IReadOnlyList<RuleDescriptor> rules,
        bool isSingleRuleQuery,
        ReportFormat format,
        TextWriter writer,
        bool? useAnsi = null)
    {
        if (format == ReportFormat.Json)
        {
            using var buffer = new MemoryStream();
            using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                json.WriteStartObject();
                json.WriteNumber("schemaVersion", SchemaConstants.CurrentSchemaVersion);
                json.WriteString("toolVersion", DoctorReport.CurrentToolVersion);
                json.WriteString("command", "explain");
                json.WriteNumber("totalRules", rules.Count);
                json.WriteStartArray("rules");

                foreach (var r in rules)
                {
                    json.WriteStartObject();
                    json.WriteString("id", r.Id);
                    json.WriteString("category", r.Category);
                    json.WriteString("severity", r.DefaultSeverity.ToString());
                    json.WriteString("certainty", r.DefaultCertainty.ToString());
                    json.WriteString("shortDescription", r.ShortDescription);
                    json.WriteString("recommendedFix", r.DefaultRecommendedFix);
                    json.WriteString("helpUri", r.HelpUri);
                    json.WriteString("beforeSnippet", r.BeforeSnippet);
                    json.WriteString("afterSnippet", r.AfterSnippet);
                    json.WriteEndObject();
                }

                json.WriteEndArray();
                json.WriteEndObject();
            }

            writer.WriteLine(Encoding.UTF8.GetString(buffer.ToArray()));
            return;
        }

        var ansi = useAnsi ?? TextReportRenderer.ShouldUseAnsiColor(writer);

        if (isSingleRuleQuery && rules.Count == 1)
        {
            var r = rules[0];
            var idText = Style(r.Id, AnsiBold, ansi);
            var sevText = Style(r.DefaultSeverity.ToString(), GetSeverityAnsiColor(r.DefaultSeverity), ansi);
            var certText = Style(r.DefaultCertainty.ToString(), GetCertaintyAnsiColor(r.DefaultCertainty), ansi);
            writer.WriteLine($"{idText} [{sevText} | {certText} | {r.Category}]");
            writer.WriteLine($"Summary: {r.ShortDescription}");
            writer.WriteLine($"{Style("Fix:", AnsiGreen, ansi)}     {r.DefaultRecommendedFix}");
            if (!string.IsNullOrWhiteSpace(r.HelpUri))
            {
                writer.WriteLine($"{Style("Docs:", AnsiCyan, ansi)}    {r.HelpUri}");
            }

            if (!string.IsNullOrWhiteSpace(r.BeforeSnippet))
            {
                writer.WriteLine();
                writer.WriteLine(Style("Before:", AnsiYellow, ansi));
                foreach (var line in r.BeforeSnippet.Split('\n'))
                {
                    writer.WriteLine($"  {line.TrimEnd('\r')}");
                }
            }

            if (!string.IsNullOrWhiteSpace(r.AfterSnippet))
            {
                writer.WriteLine();
                writer.WriteLine(Style("After:", AnsiGreen, ansi));
                foreach (var line in r.AfterSnippet.Split('\n'))
                {
                    writer.WriteLine($"  {line.TrimEnd('\r')}");
                }
            }

            return;
        }

        writer.WriteLine(Style($"spt-il2cpp-doctor v{DoctorReport.CurrentToolVersion} :: explain ({rules.Count} rules)", AnsiBold, ansi));
        writer.WriteLine();
        foreach (var r in rules)
        {
            var idCol = Style($"{r.Id,-27}", AnsiBold, ansi);
            var sevCol = Style($"{r.DefaultSeverity,-7}", GetSeverityAnsiColor(r.DefaultSeverity), ansi);
            var certCol = Style($"{r.DefaultCertainty,-14}", GetCertaintyAnsiColor(r.DefaultCertainty), ansi);
            writer.WriteLine($"{idCol} [{sevCol} | {certCol} | {r.Category,-14}] {r.ShortDescription}");
        }

        writer.WriteLine();
        writer.WriteLine(Style("Run 'spt-il2cpp-doctor explain <RULE_ID>' for detailed fix guidance and Before/After C# examples.", AnsiDim, ansi));
    }

    private static string Style(string text, string ansiCode, bool enabled) =>
        enabled ? $"{ansiCode}{text}{AnsiReset}" : text;

    private static string GetSeverityAnsiColor(DiagnosticSeverity severity) =>
        severity switch
        {
            DiagnosticSeverity.Error => AnsiRed,
            DiagnosticSeverity.Warning => AnsiYellow,
            _ => AnsiCyan,
        };

    private static string GetCertaintyAnsiColor(DiagnosticCertainty certainty) =>
        certainty switch
        {
            DiagnosticCertainty.ConfirmedTrap => AnsiRed,
            DiagnosticCertainty.ApiDiffHandoff => AnsiYellow,
            _ => AnsiCyan,
        };

    private static void WriteUsage(TextWriter writer, string? topic)
    {
        writer.WriteLine($"spt-il2cpp-doctor v{DoctorReport.CurrentToolVersion} (read-only SPT 5.0 BepInXDX companion & 4.1 -> 5.0 IL2CPP upgrader)");
        writer.WriteLine();

        switch (topic)
        {
            case "scan":
                writer.WriteLine("Command: scan");
                writer.WriteLine("  Run unified project/manifest checks, compiled .dll patch/API checks, and in-memory Roslyn IL2CPP analyzers.");
                writer.WriteLine();
                writer.WriteLine("Usage:");
                writer.WriteLine("  spt-il2cpp-doctor scan [sln|slnx|csproj|dll|dir] [options]  (target defaults to '.')");
                WriteAnalyzeOptionsBlock(writer);
                writer.WriteLine();
                writer.WriteLine("Examples:");
                writer.WriteLine("  spt-il2cpp-doctor scan --spt-dir D:\\SPT5.0");
                writer.WriteLine("  spt-il2cpp-doctor scan ./MyMod.sln --spt-dir D:\\SPT5.0");
                writer.WriteLine("  spt-il2cpp-doctor scan ./MyMod.csproj --certainty ConfirmedTrap --limit 10 --format json");
                writer.WriteLine("  spt-il2cpp-doctor scan ./MyMod.sln -o ../porting-report.md --sarif ../results.sarif");
                break;

            case "check-project":
                writer.WriteLine("Command: check-project");
                writer.WriteLine("  Audit .sln/.slnx/.csproj TargetFramework (net10.0), nuget.config source mappings, server package traps, interop shadowing, and legacy GUID/data paths.");
                writer.WriteLine();
                writer.WriteLine("Usage:");
                writer.WriteLine("  spt-il2cpp-doctor check-project [sln|slnx|csproj|dir] [options]  (target defaults to '.')");
                WriteAnalyzeOptionsBlock(writer, supportsSpt4: false);
                writer.WriteLine();
                writer.WriteLine("Examples:");
                writer.WriteLine("  spt-il2cpp-doctor check-project");
                writer.WriteLine("  spt-il2cpp-doctor check-project ./MyMod.csproj");
                writer.WriteLine("  spt-il2cpp-doctor check-project --spt-dir D:\\SPT5.0 --format json");
                break;

            case "check-patches":
                writer.WriteLine("Command: check-patches");
                writer.WriteLine("  Inspect compiled mod .dll Harmony & ModulePatch targets for AOT inlining, shared RVAs, synthetic overloads, and signature mismatches.");
                writer.WriteLine();
                writer.WriteLine("Usage:");
                writer.WriteLine("  spt-il2cpp-doctor check-patches <dll|dir> [options]");
                WriteAnalyzeOptionsBlock(writer);
                writer.WriteLine();
                writer.WriteLine("Examples:");
                writer.WriteLine("  spt-il2cpp-doctor check-patches ./bin/Release/net10.0/MyMod.dll --spt-dir D:\\SPT5.0");
                writer.WriteLine("  spt-il2cpp-doctor check-patches ./plugins/MyMod --certainty ConfirmedTrap --format sarif");
                break;

            case "diff-api":
                writer.WriteLine("Command: diff-api");
                writer.WriteLine("  Compare compiled mod .dll type/member references against SPT 5.0 interop and split EscapeFromTushonka assemblies.");
                writer.WriteLine();
                writer.WriteLine("Usage:");
                writer.WriteLine("  spt-il2cpp-doctor diff-api <dll|dir> --spt-dir <dir> [options]");
                WriteAnalyzeOptionsBlock(writer, spt5Required: true);
                writer.WriteLine();
                writer.WriteLine("Examples:");
                writer.WriteLine("  spt-il2cpp-doctor diff-api ./MyMod41.dll --spt-dir D:\\SPT5.0 --full");
                writer.WriteLine("  spt-il2cpp-doctor diff-api ./MyMod41.dll -o ../api-diff.md");
                break;

            case "map-symbols":
                writer.WriteLine("Command: map-symbols");
                writer.WriteLine("  Map SPT 4.1 numbered methods (method_N / smethod_N / vmethod_N) to SPT 5.0 symbols via neighbor anchoring and signature scoring.");
                writer.WriteLine();
                writer.WriteLine("Usage:");
                writer.WriteLine("  spt-il2cpp-doctor map-symbols <symbol-or-dll> --spt4-dir <dir> --spt-dir <dir> [--format text|json] [-o <file>] [--redact-paths]");
                writer.WriteLine();
                writer.WriteLine("Options:");
                writer.WriteLine("  --spt4-dir <dir>         SPT 4.1 root or Managed directory (defaults to $env:SPT4_DIR)");
                writer.WriteLine("  --spt-dir <dir>          Target SPT IL2CPP root or BepInEx/interop directory (alias: --spt5-dir, mutually exclusive; defaults to $env:SPT_DIR / $env:SPT5_DIR)");
                writer.WriteLine("  -f, --format <fmt>       Output format: text or json (inferred from -o .json)");
                writer.WriteLine("  -o, --out <file>         Write report to file (guarded against input/SPT-dir overlap)");
                writer.WriteLine("  --redact-paths           Scrub local user, workspace, and SPT directory prefixes from output");
                writer.WriteLine("  -h, --help               Show command help");
                writer.WriteLine();
                writer.WriteLine("Examples:");
                writer.WriteLine("  spt-il2cpp-doctor map-symbols EFT.LocalGame.smethod_8 --spt4-dir D:\\SPT --spt-dir D:\\SPT5.0");
                writer.WriteLine("  spt-il2cpp-doctor map-symbols ./MyMod41.dll --format json");
                break;

            case "inspect":
                writer.WriteLine("Command: inspect");
                writer.WriteLine("  Inspect an SPT 5.0 type or member offline (hierarchy, [ObfuscatedName], non-blittable ValueType box status, RVA sharers, SharedBodyGuard, .pdata, & 1-3 hop [InlinedInto] callers).");
                writer.WriteLine("  Whole-type queries hide unpatchable generated field accessors by default (pass --include-field-accessors to show all; explicit Type.Member queries always include them).");
                writer.WriteLine();
                writer.WriteLine("Usage:");
                writer.WriteLine("  spt-il2cpp-doctor inspect <TypeOrMember> --spt-dir <dir> [--filter <text>] [--patchable-only] [--caller-depth <1..3>] [--limit <N>] [--include-field-accessors] [--members] [--format text|json] [-o <file>] [--redact-paths]");
                writer.WriteLine();
                writer.WriteLine("Options:");
                writer.WriteLine("  --spt-dir <dir>              Target SPT IL2CPP root or BepInEx/interop directory (alias: --spt5-dir, mutually exclusive; defaults to $env:SPT_DIR / $env:SPT5_DIR)");
                writer.WriteLine("  --filter <substring>         Case-insensitive substring filter over method name, signature, and [ObfuscatedName]");
                writer.WriteLine("  --patchable-only             Show only methods with verdict Patchable (mutually exclusive with --include-field-accessors)");
                writer.WriteLine("  --caller-depth <1..3>        Expand [InlinedInto] caller hops up to depth 1-3 (default: 1; stops at Patchable/global/unmapped)");
                writer.WriteLine("  --limit <N>                  Cap returned methods (>= 0; 0 = summary-only, preserving full type summary counts)");
                writer.WriteLine("  --include-field-accessors    Include unpatchable generated field accessors on whole-type queries");
                writer.WriteLine("  --members                    Include grouped properties, non-plumbing CLR fields, and direct nested types in text and JSON output");
                writer.WriteLine("  -f, --format <fmt>           Output format: text or json (inferred from -o .json)");
                writer.WriteLine("  -o, --out <file>             Write report to file (guarded against input/SPT-dir overlap)");
                writer.WriteLine("  --redact-paths               Scrub local user, workspace, and SPT directory prefixes from output");
                writer.WriteLine("  -h, --help                   Show command help");
                writer.WriteLine();
                writer.WriteLine("Examples:");
                writer.WriteLine("  spt-il2cpp-doctor inspect EFT.Player --spt-dir D:\\SPT5.0 --limit 10");
                writer.WriteLine("  spt-il2cpp-doctor inspect 'EFT.HealthSystem.BaseHealthController`1+BodyPartHealHelper' --spt-dir D:\\SPT5.0 --members");
                writer.WriteLine("  spt-il2cpp-doctor inspect EFT.AbstractGame.get_InRaid --spt-dir D:\\SPT5.0 --format json");
                break;

            case "find":
                writer.WriteLine("Command: find");
                writer.WriteLine("  Search SPT 5.0 interop types and [ObfuscatedName] attributes offline, or symbolicate crash-offset RVAs via MethodAddressToToken.db and GameAssembly.dll .pdata.");
                writer.WriteLine();
                writer.WriteLine("Usage:");
                writer.WriteLine("  spt-il2cpp-doctor find <query> --spt-dir <dir> [--limit <N>] [--format text|json] [-o <file>] [--redact-paths]");
                writer.WriteLine("  spt-il2cpp-doctor find --rva <addr> --spt-dir <dir> [--limit <N>] [--format text|json] [-o <file>] [--redact-paths]");
                writer.WriteLine();
                writer.WriteLine("Options:");
                writer.WriteLine("  --rva <addr>             Symbolicate a native RVA (0xHEX, plain hex, sub_<HEX>, GameAssembly.dll+0xHEX; mutually exclusive with <query>)");
                writer.WriteLine("  --spt-dir <dir>          Target SPT IL2CPP root or BepInEx/interop directory (alias: --spt5-dir, mutually exclusive; defaults to $env:SPT_DIR / $env:SPT5_DIR)");
                writer.WriteLine("  --limit <N>              Cap returned matches (>= 0; default: 25; 0 = summary-only)");
                writer.WriteLine("  -f, --format <fmt>       Output format: text or json (inferred from -o .json)");
                writer.WriteLine("  -o, --out <file>         Write report to file (guarded against input/SPT-dir overlap)");
                writer.WriteLine("  --redact-paths           Scrub local user, workspace, and SPT directory prefixes from output");
                writer.WriteLine("  -h, --help               Show command help");
                writer.WriteLine();
                writer.WriteLine("Examples:");
                writer.WriteLine("  spt-il2cpp-doctor find HealthController --spt-dir D:\\SPT5.0");
                writer.WriteLine("  spt-il2cpp-doctor find GClass3921 --spt-dir D:\\SPT5.0 --format json");
                writer.WriteLine("  spt-il2cpp-doctor find --rva 0x1A2B30 --spt-dir D:\\SPT5.0");
                break;

            case "explain":
                writer.WriteLine("Command: explain");
                writer.WriteLine($"  List all {RuleCatalog.All.Count} diagnostic rules or show detailed fix guidance and Before/After C# examples for one rule.");
                writer.WriteLine();
                writer.WriteLine("Usage:");
                writer.WriteLine("  spt-il2cpp-doctor explain [ruleId] [--format text|json] [-o <file>]");
                writer.WriteLine();
                writer.WriteLine("Options:");
                writer.WriteLine("  -f, --format <fmt>       Output format: text or json (inferred from -o .json)");
                writer.WriteLine("  -o, --out <file>         Write rule reference to file (guarded against protected file/SPT-dir overlap)");
                writer.WriteLine("  -h, --help               Show command help");
                writer.WriteLine();
                writer.WriteLine("Examples:");
                writer.WriteLine("  spt-il2cpp-doctor explain");
                writer.WriteLine("  spt-il2cpp-doctor explain SPTIL015");
                writer.WriteLine("  spt-il2cpp-doctor explain SPTIL008 --format json");
                break;

            default:
                writer.WriteLine("Quick Start:");
                writer.WriteLine("  $env:SPT_DIR = \"D:\\SPT5.0\"                           # Set once per shell (optional; or pass --spt-dir)");
                writer.WriteLine("  spt-il2cpp-doctor scan .                            # Audit project, .dll patches, API diffs, & C# IL2CPP rules");
                writer.WriteLine("  spt-il2cpp-doctor inspect EFT.Player --limit 10     # Inspect type methods, RVAs, & 1-3 hop inlined callers");
                writer.WriteLine("  spt-il2cpp-doctor find HealthController             # Search types/[ObfuscatedName] or --rva crash offsets");
                writer.WriteLine();
                writer.WriteLine("Commands:");
                writer.WriteLine("  scan [path]              Unified SPT 5.0 manifest, binary detour/API, and Roslyn IL2CPP scan (defaults to '.')");
                writer.WriteLine("  inspect <type|member>    Inspect SPT 5.0 type/method metadata, RVAs, SharedBodyGuard, & 1-3 hop callers");
                writer.WriteLine("  find <query|--rva>       Search SPT 5.0 types/[ObfuscatedName] or symbolicate crash-offset RVAs");
                writer.WriteLine("  check-project [path]     Check .sln/.slnx/.csproj TFM, nuget.config mappings, and manifest traps (defaults to '.')");
                writer.WriteLine("  check-patches <dll|dir>  Check Harmony & ModulePatch targets for inlining, shared RVAs, and signatures");
                writer.WriteLine($"  explain [ruleId]         List all {RuleCatalog.All.Count} diagnostic rules or explain a specific rule ID");
                writer.WriteLine("  diff-api <dll|dir>       Diff compiled 4.1/5.0 mod references against SPT 5.0 interop & split assemblies");
                writer.WriteLine("  map-symbols <sym|dll>    Map SPT 4.1 method_N/smethod_N symbols to SPT 5.0 targets");
                writer.WriteLine();
                writer.WriteLine("Common Options:");
                writer.WriteLine("  --spt-dir <dir>              Target SPT IL2CPP root or BepInEx/interop directory (alias: --spt5-dir, mutually exclusive; falls back to $env:SPT_DIR / $env:SPT5_DIR)");
                writer.WriteLine("  --spt4-dir <dir>             SPT 4.1 root directory for map-symbols & inline enrichment on scan/check-patches/diff-api (falls back to $env:SPT4_DIR)");
                writer.WriteLine("  -f, --format <fmt>           text | markdown (md) | json | sarif (text | json for inspect, find, map-symbols & explain)");
                writer.WriteLine("  -o, --out <file>             Write report to file (inferred format from .md/.json/.sarif; overlap-guarded)");
                writer.WriteLine("  --sarif <file>               Also emit SARIF 2.1.0 report in the same analysis pass");
                writer.WriteLine("  --certainty <tiers>          Filter by ConfirmedTrap, ManualCheck, ApiDiffHandoff (repeatable/comma-separated)");
                writer.WriteLine("  --rule <ids>                 Filter by rule ID(s) (repeatable/comma-separated, case-insensitive)");
                writer.WriteLine("  --exclude-rule <ids>         Exclude rule ID(s) (mutually exclusive with --rule; repeatable/comma-separated)");
                writer.WriteLine("  --baseline <file.json>       Suppress diagnostics already present in a prior doctor-report v1 JSON");
                writer.WriteLine("  --limit <N>                  Cap returned diagnostics/methods (0 = summary-only; preserves full summary & --fail-on)");
                writer.WriteLine("  --include-field-accessors    Include unpatchable generated field accessors on whole-type inspect queries");
                writer.WriteLine("  --members                    Include grouped properties, non-plumbing CLR fields, and nested types on inspect queries");
                writer.WriteLine("  --filter <substring>         Filter inspect methods by name, signature, or [ObfuscatedName]");
                writer.WriteLine("  --patchable-only             Show only Patchable methods on inspect queries");
                writer.WriteLine("  --caller-depth <1..3>        Expand recursive [InlinedInto] callers on inspect queries (default: 1)");
                writer.WriteLine("  --full                       Show all ApiDiffHandoff rows in text/markdown output");
                writer.WriteLine("  --redact-paths               Scrub local user, workspace, and SPT directory prefixes from output");
                writer.WriteLine("  --fail-on <level>            Exit 1 threshold: error (default) | warn (warning) | none");
                writer.WriteLine("  -h, --help                   Show overview, 'help [command]', or 'spt-il2cpp-doctor <command> --help'");
                writer.WriteLine("  -v, --version                Print tool version (alias: 'version')");
                writer.WriteLine();
                writer.WriteLine("IDE companion:");
                writer.WriteLine("  Install NuGet package 'SptIl2CppDoctor.Analyzers' for live Visual Studio/Rider diagnostics and Alt+Enter CodeFixes.");
                break;
        }

        writer.WriteLine();
        writer.WriteLine("Exit codes:");
        if (topic is "inspect" or "find" or "map-symbols" or "explain")
        {
            writer.WriteLine("  0  Success");
            writer.WriteLine("  2  Invalid CLI usage, unsafe output path, or unreadable target/SPT directory");
        }
        else if (topic is null)
        {
            writer.WriteLine("  0  Clean run (or findings below --fail-on threshold; find, inspect, map-symbols, and explain exit 0 or 2)");
            writer.WriteLine("  1  Analysis command (scan, check-project, check-patches, diff-api) breached --fail-on threshold (default: error; use --fail-on warn to also fail on warnings like SPTIL008 and MOVED_ASSEMBLY; note: --certainty ConfirmedTrap excludes all ApiDiffHandoff rules, including Error-level MISSING_TYPE/MISSING_MEMBER)");
            writer.WriteLine("  2  Invalid CLI usage, unsafe output path, or unreadable target/SPT directory");
        }
        else
        {
            writer.WriteLine("  0  Clean run (or findings below --fail-on threshold)");
            writer.WriteLine("  1  Diagnostics breached --fail-on threshold (default: error; use --fail-on warn to also fail on warnings like SPTIL008 and MOVED_ASSEMBLY; note: --certainty ConfirmedTrap excludes all ApiDiffHandoff rules, including Error-level MISSING_TYPE/MISSING_MEMBER)");
            writer.WriteLine("  2  Invalid CLI usage, unsafe output path, or unreadable target/SPT directory");
        }
    }

    private static void WriteAnalyzeOptionsBlock(TextWriter writer, bool spt5Required = false, bool supportsSpt4 = true)
    {
        writer.WriteLine();
        writer.WriteLine("Options:");
        writer.WriteLine(spt5Required
            ? "  --spt-dir <dir>          Required target SPT IL2CPP root or BepInEx/interop directory (alias: --spt5-dir, mutually exclusive; defaults to $env:SPT_DIR / $env:SPT5_DIR)"
            : "  --spt-dir <dir>          Optional target SPT IL2CPP root or BepInEx/interop directory (alias: --spt5-dir, mutually exclusive; defaults to $env:SPT_DIR / $env:SPT5_DIR)");
        if (supportsSpt4)
        {
            writer.WriteLine("  --spt4-dir <dir>         Optional SPT 4.1 root directory for inline method_N mapping (defaults to $env:SPT4_DIR when --spt-dir is active)");
        }
        writer.WriteLine("  -f, --format <fmt>       text (default) | markdown (md) | json | sarif (inferred from -o extension)");
        writer.WriteLine("  -o, --out <file>         Write report to file (UTF-8 no BOM; guarded against input/SPT-dir overlap)");
        writer.WriteLine("  --sarif <file>           Also write SARIF 2.1.0 sidecar file in the same analysis pass");
        writer.WriteLine("  --certainty <tiers>      Filter by ConfirmedTrap, ManualCheck, ApiDiffHandoff (repeatable/comma-separated)");
        writer.WriteLine("  --rule <ids>             Filter by rule ID(s) (repeatable/comma-separated, case-insensitive)");
        writer.WriteLine("  --exclude-rule <ids>     Exclude rule ID(s) (mutually exclusive with --rule; repeatable/comma-separated)");
        writer.WriteLine("  --baseline <file.json>   Suppress diagnostics already present in a prior doctor-report v1 JSON");
        writer.WriteLine("  --limit <N>              Cap returned diagnostics (>= 0; 0 = summary-only, preserving --fail-on truth)");
        writer.WriteLine("  --full                   Disable 20-row ApiDiffHandoff display cap in text/markdown output");
        writer.WriteLine("  --redact-paths           Scrub local user, workspace, and SPT directory prefixes from output");
        writer.WriteLine("  --fail-on <level>        Exit 1 threshold: error (default) | warn (warning) | none");
        writer.WriteLine("  -h, --help               Show command help");
    }
}
