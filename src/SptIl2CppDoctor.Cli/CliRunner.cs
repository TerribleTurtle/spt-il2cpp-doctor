using SptIl2CppDoctor.Core.Analysis;
using SptIl2CppDoctor.Core.Formatting;
using SptIl2CppDoctor.Core.Models;

namespace SptIl2CppDoctor.Cli;

public static class CliRunner
{
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            WriteUsage(stdout);
            return 0;
        }

        if (args[0] is "-v" or "--version" or "version")
        {
            stdout.WriteLine(DoctorReport.CurrentToolVersion);
            return 0;
        }

        var command = args[0];
        if (command is not ("check-patches" or "diff-api" or "check-project" or "map-symbols" or "scan"))
        {
            stderr.WriteLine(
                $"Unknown command '{command}'. Expected 'check-project', 'check-patches', 'diff-api', 'map-symbols', or 'scan'.");
            return 2;
        }

        if (!TryParseCommandOptions(
                args.AsSpan(1),
                out var targetArg,
                out var spt4Dir,
                out var spt5Dir,
                out var format,
                out var failOn,
                out var explicitFailOn,
                out var showHelp,
                out var parseError))
        {
            stderr.WriteLine(parseError);
            return 2;
        }

        if (showHelp)
        {
            WriteUsage(stdout);
            return 0;
        }

        if (string.IsNullOrWhiteSpace(targetArg))
        {
            stderr.WriteLine($"Missing required target argument for '{command}'.");
            return 2;
        }

        if (command == "diff-api" && string.IsNullOrWhiteSpace(spt5Dir))
        {
            stderr.WriteLine("Command 'diff-api' requires '--spt5-dir <dir>'.");
            return 2;
        }

        if (command == "map-symbols")
        {
            if (string.IsNullOrWhiteSpace(spt4Dir) || string.IsNullOrWhiteSpace(spt5Dir))
            {
                stderr.WriteLine("Command 'map-symbols' requires both '--spt4-dir <dir>' and '--spt5-dir <dir>'.");
                return 2;
            }

            if (format == ReportFormat.Sarif)
            {
                stderr.WriteLine("Command 'map-symbols' supports '--format text' or '--format json'.");
                return 2;
            }

            if (explicitFailOn)
            {
                stderr.WriteLine("Option '--fail-on' is not supported for 'map-symbols'.");
                return 2;
            }
        }
        else if (!string.IsNullOrWhiteSpace(spt4Dir))
        {
            stderr.WriteLine($"Option '--spt4-dir' is not supported for '{command}'.");
            return 2;
        }

        if (!string.IsNullOrWhiteSpace(spt4Dir) && !Directory.Exists(spt4Dir))
        {
            stderr.WriteLine($"Specified --spt4-dir does not exist: '{spt4Dir}'.");
            return 2;
        }

        if (!string.IsNullOrWhiteSpace(spt5Dir) && !Directory.Exists(spt5Dir))
        {
            stderr.WriteLine($"Specified --spt5-dir does not exist: '{spt5Dir}'.");
            return 2;
        }

        try
        {
            switch (command)
            {
                case "check-patches":
                case "diff-api":
                {
                    if (!TryResolveTargetDlls(targetArg, out var dllPaths, out var targetError))
                    {
                        stderr.WriteLine(targetError);
                        return 2;
                    }

                    var report = command == "check-patches"
                        ? PatchSafetyAnalyzer.Analyze(dllPaths, spt5Dir)
                        : BinaryApiDiffer.Analyze(dllPaths, spt5Dir!);

                    ReportFormatter.Format(report, format, stdout);
                    return report.BreachesThreshold(failOn) ? 1 : 0;
                }

                case "check-project":
                {
                    var report = ProjectHealthAnalyzer.Analyze(targetArg, spt5Dir);
                    ReportFormatter.Format(report, format, stdout);
                    return report.BreachesThreshold(failOn) ? 1 : 0;
                }

                case "map-symbols":
                {
                    var symReport = SymbolAnchorMapper.Map(targetArg, spt4Dir!, spt5Dir!);
                    ReportFormatter.Format(symReport, format, stdout);
                    return 0;
                }

                case "scan":
                default:
                {
                    var scanReport = UnifiedEngineScanner.Scan(targetArg, spt5Dir);
                    ReportFormatter.Format(scanReport, format, stdout);
                    return scanReport.BreachesThreshold(failOn) ? 1 : 0;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or BadImageFormatException or UnauthorizedAccessException)
        {
            stderr.WriteLine($"Analysis failed: {ex.Message}");
            return 2;
        }
    }

    private static bool TryResolveTargetDlls(
        string targetPath,
        out IReadOnlyList<string> dllPaths,
        out string? error)
    {
        if (File.Exists(targetPath))
        {
            if (!targetPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                dllPaths = [];
                error = $"Target file '{targetPath}' is not a .dll assembly.";
                return false;
            }

            dllPaths = [Path.GetFullPath(targetPath)];
            error = null;
            return true;
        }

        if (Directory.Exists(targetPath))
        {
            var found = Directory.EnumerateFiles(targetPath, "*.dll", SearchOption.TopDirectoryOnly)
                .Select(Path.GetFullPath)
                .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (found.Length == 0)
            {
                dllPaths = [];
                error = $"Directory '{targetPath}' contains zero .dll files.";
                return false;
            }

            dllPaths = found;
            error = null;
            return true;
        }

        dllPaths = [];
        error = $"Target path does not exist: '{targetPath}'.";
        return false;
    }

    private static bool TryParseCommandOptions(
        ReadOnlySpan<string> args,
        out string? targetArg,
        out string? spt4Dir,
        out string? spt5Dir,
        out ReportFormat format,
        out FailOnThreshold failOn,
        out bool explicitFailOn,
        out bool showHelp,
        out string? error)
    {
        targetArg = null;
        spt4Dir = null;
        spt5Dir = null;
        format = ReportFormat.Text;
        failOn = FailOnThreshold.Error;
        explicitFailOn = false;
        showHelp = false;
        error = null;

        var i = 0;
        while (i < args.Length)
        {
            var token = args[i];
            if (token is "-h" or "--help")
            {
                showHelp = true;
                return true;
            }

            if (token == "--spt4-dir")
            {
                if (i + 1 >= args.Length)
                {
                    error = "Missing directory argument after '--spt4-dir'.";
                    return false;
                }
                spt4Dir = args[++i];
                i++;
                continue;
            }

            if (token == "--spt5-dir")
            {
                if (i + 1 >= args.Length)
                {
                    error = "Missing directory argument after '--spt5-dir'.";
                    return false;
                }
                spt5Dir = args[++i];
                i++;
                continue;
            }

            if (token == "--format")
            {
                if (i + 1 >= args.Length)
                {
                    error = "Missing value after '--format' (expected text|json|sarif).";
                    return false;
                }

                var rawFmt = args[++i];
                if (rawFmt.Equals("text", StringComparison.OrdinalIgnoreCase))
                {
                    format = ReportFormat.Text;
                }
                else if (rawFmt.Equals("json", StringComparison.OrdinalIgnoreCase))
                {
                    format = ReportFormat.Json;
                }
                else if (rawFmt.Equals("sarif", StringComparison.OrdinalIgnoreCase))
                {
                    format = ReportFormat.Sarif;
                }
                else
                {
                    error = $"Unsupported --format '{rawFmt}'. Expected 'text', 'json', or 'sarif'.";
                    return false;
                }

                i++;
                continue;
            }

            if (token == "--fail-on")
            {
                if (i + 1 >= args.Length)
                {
                    error = "Missing value after '--fail-on' (expected error|warn|none).";
                    return false;
                }

                explicitFailOn = true;
                var rawFail = args[++i];
                if (rawFail.Equals("error", StringComparison.OrdinalIgnoreCase))
                {
                    failOn = FailOnThreshold.Error;
                }
                else if (rawFail.Equals("warn", StringComparison.OrdinalIgnoreCase) ||
                         rawFail.Equals("warning", StringComparison.OrdinalIgnoreCase))
                {
                    failOn = FailOnThreshold.Warn;
                }
                else if (rawFail.Equals("none", StringComparison.OrdinalIgnoreCase))
                {
                    failOn = FailOnThreshold.None;
                }
                else
                {
                    error = $"Unsupported --fail-on '{rawFail}'. Expected 'error', 'warn', or 'none'.";
                    return false;
                }

                i++;
                continue;
            }

            if (token.StartsWith('-'))
            {
                error = $"Unknown option '{token}'.";
                return false;
            }

            if (targetArg is not null)
            {
                error = $"Unexpected extra positional argument '{token}'.";
                return false;
            }

            targetArg = token;
            i++;
        }

        return true;
    }

    private static void WriteUsage(TextWriter writer)
    {
        writer.WriteLine($"spt-il2cpp-doctor v{DoctorReport.CurrentToolVersion} (read-only SPT 4.1 -> 5.0 IL2CPP porting doctor)");
        writer.WriteLine();
        writer.WriteLine("Usage:");
        writer.WriteLine("  spt-il2cpp-doctor check-project <sln-or-csproj-or-dir> [--spt5-dir <dir>] [--format text|json|sarif] [--fail-on error|warn|none]");
        writer.WriteLine("  spt-il2cpp-doctor check-patches <dll-or-dir> [--spt5-dir <dir>] [--format text|json|sarif] [--fail-on error|warn|none]");
        writer.WriteLine("  spt-il2cpp-doctor diff-api <dll-or-dir> --spt5-dir <dir> [--format text|json|sarif] [--fail-on error|warn|none]");
        writer.WriteLine("  spt-il2cpp-doctor map-symbols <symbol-or-dll> --spt4-dir <dir> --spt5-dir <dir> [--format text|json]");
        writer.WriteLine("  spt-il2cpp-doctor scan <path> [--spt5-dir <dir>] [--format text|json|sarif] [--fail-on error|warn|none]");
        writer.WriteLine("  spt-il2cpp-doctor --help | --version");
    }
}
