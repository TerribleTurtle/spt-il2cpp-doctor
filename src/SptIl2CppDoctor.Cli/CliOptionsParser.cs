using System.Globalization;
using SptIl2CppDoctor.Core.Analysis;
using SptIl2CppDoctor.Core.Models;

namespace SptIl2CppDoctor.Cli;

public sealed class CliUsageException(string message) : Exception(message);

public abstract record ParsedCliCommand;

public sealed record HelpCliCommand(string? Topic) : ParsedCliCommand;

public sealed record VersionCliCommand : ParsedCliCommand;

public sealed record AnalyzeCliCommand(
    string CommandName,
    string Target,
    string? Spt5Dir,
    ReportFormat Format,
    FailOnThreshold FailOn,
    bool Full,
    string? OutputPath,
    string? SarifPath,
    IReadOnlySet<DiagnosticCertainty>? Certainties,
    IReadOnlySet<string>? RuleIds,
    int? Limit,
    string? Spt4Dir = null,
    bool IsExplicitSpt4Dir = false,
    IReadOnlySet<string>? ExcludeRuleIds = null,
    string? BaselinePath = null,
    bool RedactPaths = false) : ParsedCliCommand;

public sealed record MapSymbolsCliCommand(
    string Target,
    string Spt4Dir,
    string Spt5Dir,
    ReportFormat Format,
    string? OutputPath,
    bool RedactPaths = false) : ParsedCliCommand;

public sealed record InspectCliCommand(
    string Target,
    string Spt5Dir,
    ReportFormat Format,
    string? OutputPath,
    int? Limit = null,
    bool IncludeFieldAccessors = false,
    bool IncludeMembers = false,
    string? Filter = null,
    bool PatchableOnly = false,
    int CallerDepth = 1,
    bool RedactPaths = false) : ParsedCliCommand;

public sealed record FindCliCommand(
    string? Query,
    string? Rva,
    string Spt5Dir,
    ReportFormat Format,
    string? OutputPath,
    int Limit = InteropFinder.DefaultLimit,
    bool RedactPaths = false) : ParsedCliCommand;

public sealed record ExplainCliCommand(
    string? RuleId,
    ReportFormat Format,
    string? OutputPath) : ParsedCliCommand;

public static class CliOptionsParser
{
    public static readonly IReadOnlyList<string> KnownCommands =
    [
        "scan",
        "check-project",
        "check-patches",
        "diff-api",
        "map-symbols",
        "inspect",
        "find",
        "explain",
    ];

    public static ParsedCliCommand Parse(
        IReadOnlyList<string> args,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        ArgumentNullException.ThrowIfNull(args);

        var readEnv = BuildHermeticEnvironmentReader(getEnvironmentVariable);

        if (args.Count == 0)
        {
            return new HelpCliCommand(null);
        }

        var first = args[0];
        if (first is "-h" or "--help" or "help")
        {
            if (args.Count == 1)
            {
                return new HelpCliCommand(null);
            }

            if (args.Count == 2)
            {
                var topicCandidate = args[1].Trim();
                if (topicCandidate is "-h" or "--help")
                {
                    return new HelpCliCommand(null);
                }

                if (IsKnownCommand(topicCandidate))
                {
                    return new HelpCliCommand(topicCandidate);
                }

                throw new CliUsageException(
                    $"Unknown help topic '{args[1]}'. Expected 'scan', 'check-project', 'check-patches', 'diff-api', 'map-symbols', 'inspect', 'find', or 'explain'.");
            }

            throw new CliUsageException($"Unexpected extra argument '{args[2]}' after '{first}'.");
        }

        if (first is "-v" or "--version" or "version")
        {
            if (args.Count > 1)
            {
                throw new CliUsageException($"Option '{first}' does not accept extra arguments ('{args[1]}').");
            }

            return new VersionCliCommand();
        }

        var command = first;
        if (!IsKnownCommand(command))
        {
            if (LooksLikePathTarget(command))
            {
                var suggestedTarget = QuoteIfWhitespace(command);
                throw new CliUsageException(
                    $"Unknown command '{command}'. Did you mean 'spt-il2cpp-doctor scan {suggestedTarget}'? Run 'spt-il2cpp-doctor --help' for all commands.");
            }

            throw new CliUsageException(
                $"Unknown command '{command}'. Expected 'scan', 'check-project', 'check-patches', 'diff-api', 'map-symbols', 'inspect', 'find', or 'explain'. Run 'spt-il2cpp-doctor --help' for usage.");
        }

        var isAnalyzeCommand = command is "scan" or "check-project" or "check-patches" or "diff-api";

        string? targetArg = null;
        string? spt4Dir = null;
        string? spt5Dir = null;
        string? explicitSptDir = null;
        string? explicitSpt5Dir = null;
        ReportFormat? explicitFormat = null;
        var failOn = FailOnThreshold.Error;
        var full = false;
        string? outputPath = null;
        string? sarifPath = null;
        HashSet<DiagnosticCertainty>? certainties = null;
        HashSet<string>? ruleIds = null;
        HashSet<string>? excludeRuleIds = null;
        string? baselinePath = null;
        int? limit = null;
        var includeFieldAccessors = false;
        var includeMembers = false;
        string? inspectFilter = null;
        var patchableOnly = false;
        var callerDepth = 1;
        string? findRva = null;
        var redactPaths = false;
        var afterDoubleDash = false;

        var i = 1;
        while (i < args.Count)
        {
            var token = args[i];

            if (!afterDoubleDash && token == "--")
            {
                afterDoubleDash = true;
                i++;
                continue;
            }

            if (!afterDoubleDash && token is "-h" or "--help")
            {
                return new HelpCliCommand(command);
            }

            if (!afterDoubleDash && token.StartsWith('-') && token.Length > 1)
            {
                SplitOptionToken(token, out var optName, out var inlineValue);

                switch (optName)
                {
                    case "--spt4-dir":
                    {
                        if (command is not ("map-symbols" or "scan" or "check-patches" or "diff-api"))
                        {
                            throw new CliUsageException($"Option '--spt4-dir' is not supported for '{command}'.");
                        }

                        spt4Dir = ConsumeRequiredOptionValue(args, ref i, optName, inlineValue, "directory");
                        break;
                    }

                    case "--spt-dir":
                    case "--spt5-dir":
                    {
                        if (command == "explain")
                        {
                            throw new CliUsageException($"Option '{optName}' is not supported for 'explain'.");
                        }

                        var parsedDir = ConsumeRequiredOptionValue(args, ref i, optName, inlineValue, "directory");
                        if (optName == "--spt-dir")
                        {
                            explicitSptDir = parsedDir;
                        }
                        else
                        {
                            explicitSpt5Dir = parsedDir;
                        }

                        if (explicitSptDir is not null && explicitSpt5Dir is not null)
                        {
                            throw new CliUsageException(
                                "Options '--spt-dir' and '--spt5-dir' cannot be used together. Pass '--spt-dir <dir>' (or its alias '--spt5-dir <dir>').");
                        }

                        spt5Dir = parsedDir;
                        break;
                    }

                    case "-f":
                    case "--format":
                    {
                        var rawFmt = ConsumeRequiredOptionValue(args, ref i, optName, inlineValue, "format");
                        explicitFormat = ParseFormat(command, isAnalyzeCommand, rawFmt);
                        break;
                    }

                    case "-o":
                    case "--out":
                    {
                        outputPath = ConsumeRequiredOptionValue(args, ref i, optName, inlineValue, "file path");
                        break;
                    }

                    case "--sarif":
                    {
                        if (!isAnalyzeCommand)
                        {
                            throw new CliUsageException($"Option '--sarif' is not supported for '{command}'.");
                        }

                        sarifPath = ConsumeRequiredOptionValue(args, ref i, optName, inlineValue, "file path");
                        break;
                    }

                    case "--full":
                    {
                        if (!isAnalyzeCommand)
                        {
                            throw new CliUsageException($"Option '--full' is not supported for '{command}'.");
                        }

                        if (inlineValue is not null)
                        {
                            throw new CliUsageException("Option '--full' does not take a value.");
                        }

                        full = true;
                        i++;
                        break;
                    }

                    case "--fail-on":
                    {
                        if (!isAnalyzeCommand)
                        {
                            throw new CliUsageException($"Option '--fail-on' is not supported for '{command}'.");
                        }

                        var rawFail = ConsumeRequiredOptionValue(args, ref i, optName, inlineValue, "error|warn|none");
                        failOn = ParseFailOn(rawFail);
                        break;
                    }

                    case "--certainty":
                    {
                        if (!isAnalyzeCommand)
                        {
                            throw new CliUsageException($"Option '--certainty' is not supported for '{command}'.");
                        }

                        var rawCert = ConsumeRequiredOptionValue(
                            args,
                            ref i,
                            optName,
                            inlineValue,
                            "ConfirmedTrap|ManualCheck|ApiDiffHandoff");
                        certainties ??= [];
                        ParseCertainties(rawCert, certainties);
                        break;
                    }

                    case "--rule":
                    {
                        if (!isAnalyzeCommand)
                        {
                            throw new CliUsageException($"Option '--rule' is not supported for '{command}'.");
                        }

                        var rawRule = ConsumeRequiredOptionValue(args, ref i, optName, inlineValue, "RULE_ID");
                        ruleIds ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        ParseRuleIds(rawRule, ruleIds, "--rule");
                        break;
                    }

                    case "--exclude-rule":
                    {
                        if (!isAnalyzeCommand)
                        {
                            throw new CliUsageException($"Option '--exclude-rule' is not supported for '{command}'.");
                        }

                        var rawExclude = ConsumeRequiredOptionValue(args, ref i, optName, inlineValue, "RULE_ID");
                        excludeRuleIds ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        ParseRuleIds(rawExclude, excludeRuleIds, "--exclude-rule");
                        break;
                    }

                    case "--baseline":
                    {
                        if (!isAnalyzeCommand)
                        {
                            throw new CliUsageException($"Option '--baseline' is not supported for '{command}'.");
                        }

                        baselinePath = ConsumeRequiredOptionValue(args, ref i, optName, inlineValue, "baseline JSON file path");
                        break;
                    }

                    case "--limit":
                    {
                        if (!isAnalyzeCommand && command is not ("inspect" or "find"))
                        {
                            throw new CliUsageException($"Option '--limit' is not supported for '{command}'.");
                        }

                        var rawLimit = ConsumeRequiredOptionValue(args, ref i, optName, inlineValue, "non-negative integer");
                        if (!int.TryParse(rawLimit, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedLimit) ||
                            parsedLimit < 0)
                        {
                            throw new CliUsageException(
                                $"Invalid --limit '{rawLimit}'. Expected a non-negative integer (>= 0).");
                        }

                        limit = parsedLimit;
                        break;
                    }

                    case "--include-field-accessors":
                    {
                        if (command != "inspect")
                        {
                            throw new CliUsageException($"Option '--include-field-accessors' is not supported for '{command}'.");
                        }

                        if (inlineValue is not null)
                        {
                            throw new CliUsageException("Option '--include-field-accessors' does not take a value.");
                        }

                        includeFieldAccessors = true;
                        i++;
                        break;
                    }

                    case "--members":
                    {
                        if (command != "inspect")
                        {
                            throw new CliUsageException($"Option '--members' is not supported for '{command}'.");
                        }

                        if (inlineValue is not null)
                        {
                            throw new CliUsageException("Option '--members' does not take a value.");
                        }

                        includeMembers = true;
                        i++;
                        break;
                    }

                    case "--filter":
                    {
                        if (command != "inspect")
                        {
                            throw new CliUsageException($"Option '--filter' is not supported for '{command}'.");
                        }

                        inspectFilter = ConsumeRequiredOptionValue(args, ref i, optName, inlineValue, "substring");
                        break;
                    }

                    case "--patchable-only":
                    {
                        if (command != "inspect")
                        {
                            throw new CliUsageException($"Option '--patchable-only' is not supported for '{command}'.");
                        }

                        if (inlineValue is not null)
                        {
                            throw new CliUsageException("Option '--patchable-only' does not take a value.");
                        }

                        patchableOnly = true;
                        i++;
                        break;
                    }

                    case "--caller-depth":
                    {
                        if (command != "inspect")
                        {
                            throw new CliUsageException($"Option '--caller-depth' is not supported for '{command}'.");
                        }

                        var rawDepth = ConsumeRequiredOptionValue(args, ref i, optName, inlineValue, "integer (1..3)");
                        if (!int.TryParse(rawDepth, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedDepth) ||
                            parsedDepth is < 1 or > 3)
                        {
                            throw new CliUsageException(
                                $"Invalid --caller-depth '{rawDepth}'. Expected an integer between 1 and 3.");
                        }

                        callerDepth = parsedDepth;
                        break;
                    }

                    case "--rva":
                    {
                        if (command != "find")
                        {
                            throw new CliUsageException($"Option '--rva' is not supported for '{command}'.");
                        }

                        var rawRva = ConsumeRequiredOptionValue(args, ref i, optName, inlineValue, "hex RVA");
                        if (!InteropFinder.TryParseRva(rawRva, out _))
                        {
                            throw new CliUsageException(
                                $"Invalid --rva '{rawRva}'. Expected hex offset such as '0x1A2B30', '1A2B30', 'sub_1A2B30', or 'GameAssembly.dll+0x1A2B30'.");
                        }

                        findRva = rawRva;
                        break;
                    }

                    case "--redact-paths":
                    {
                        if (command == "explain")
                        {
                            throw new CliUsageException("Option '--redact-paths' is not supported for 'explain'.");
                        }

                        if (inlineValue is not null)
                        {
                            throw new CliUsageException("Option '--redact-paths' does not take a value.");
                        }

                        redactPaths = true;
                        i++;
                        break;
                    }

                    default:
                        throw new CliUsageException($"Unknown option '{optName}' for '{command}'.");
                }

                continue;
            }

            if (targetArg is not null)
            {
                throw new CliUsageException($"Unexpected extra positional argument '{token}'.");
            }

            targetArg = token;
            i++;
        }

        var resolvedFormat = explicitFormat ?? InferFormatFromOutputPath(command, isAnalyzeCommand, outputPath);

        if (command == "explain")
        {
            string? canonicalRuleId = null;
            if (targetArg is not null)
            {
                if (string.IsNullOrWhiteSpace(targetArg))
                {
                    throw new CliUsageException(
                        $"Rule ID argument for 'explain' cannot be empty. Run 'spt-il2cpp-doctor explain' to list all {RuleCatalog.All.Count} rules.");
                }

                if (!RuleCatalog.TryGet(targetArg, out var descriptor))
                {
                    var didYouMean = FormatDidYouMeanRules(targetArg);
                    throw new CliUsageException(
                        $"Unknown rule ID '{targetArg}'.{didYouMean} Run 'spt-il2cpp-doctor explain' to list all {RuleCatalog.All.Count} rules.");
                }

                canonicalRuleId = descriptor.Id;
            }

            return new ExplainCliCommand(canonicalRuleId, resolvedFormat, outputPath);
        }

        if (command == "find")
        {
            if (targetArg is not null && findRva is not null)
            {
                throw new CliUsageException(
                    "Command 'find' accepts either a positional type/obfuscated query OR '--rva <addr>', not both.");
            }

            if (targetArg is null && findRva is null)
            {
                throw new CliUsageException(
                    "Command 'find' requires a positional type/obfuscated query or '--rva <addr>'. Run 'spt-il2cpp-doctor find --help' for usage.");
            }

            if (targetArg is not null && string.IsNullOrWhiteSpace(targetArg))
            {
                throw new CliUsageException(
                    "Query argument for 'find' cannot be empty. Run 'spt-il2cpp-doctor find --help' for usage.");
            }

            spt5Dir ??= readEnv("SPT_DIR") ?? readEnv("SPT5_DIR");
            if (string.IsNullOrWhiteSpace(spt5Dir))
            {
                throw new CliUsageException(
                    "Command 'find' requires '--spt-dir <dir>' (or $env:SPT_DIR; alias --spt5-dir).");
            }

            return new FindCliCommand(
                Query: targetArg,
                Rva: findRva,
                Spt5Dir: spt5Dir,
                Format: resolvedFormat,
                OutputPath: outputPath,
                Limit: limit ?? InteropFinder.DefaultLimit,
                RedactPaths: redactPaths);
        }

        if (targetArg is null)
        {
            if (command is "scan" or "check-project")
            {
                targetArg = ".";
            }
            else
            {
                throw new CliUsageException(
                    $"Missing required target argument for '{command}'. Run 'spt-il2cpp-doctor {command} --help' for usage.");
            }
        }
        else if (string.IsNullOrWhiteSpace(targetArg))
        {
            if (command is "scan" or "check-project")
            {
                throw new CliUsageException(
                    $"Target argument for '{command}' cannot be empty. Omit the target to default to '.', or pass a valid path.");
            }

            throw new CliUsageException(
                $"Target argument for '{command}' cannot be empty. Run 'spt-il2cpp-doctor {command} --help' for usage.");
        }

        if (command == "map-symbols")
        {
            spt4Dir ??= readEnv("SPT4_DIR");
            spt5Dir ??= readEnv("SPT_DIR") ?? readEnv("SPT5_DIR");

            if (string.IsNullOrWhiteSpace(spt4Dir) || string.IsNullOrWhiteSpace(spt5Dir))
            {
                throw new CliUsageException(
                    "Command 'map-symbols' requires both '--spt4-dir <dir>' (or $env:SPT4_DIR) and '--spt-dir <dir>' (or $env:SPT_DIR; alias --spt5-dir).");
            }

            return new MapSymbolsCliCommand(targetArg, spt4Dir, spt5Dir, resolvedFormat, outputPath, redactPaths);
        }

        if (command == "inspect")
        {
            if (patchableOnly && includeFieldAccessors)
            {
                throw new CliUsageException(
                    "Options '--patchable-only' and '--include-field-accessors' cannot be used together (field accessors are always unpatchable).");
            }

            spt5Dir ??= readEnv("SPT_DIR") ?? readEnv("SPT5_DIR");
            if (string.IsNullOrWhiteSpace(spt5Dir))
            {
                throw new CliUsageException(
                    "Command 'inspect' requires '--spt-dir <dir>' (or $env:SPT_DIR; alias --spt5-dir).");
            }

            return new InspectCliCommand(
                targetArg,
                spt5Dir,
                resolvedFormat,
                outputPath,
                limit,
                includeFieldAccessors,
                includeMembers,
                inspectFilter,
                patchableOnly,
                callerDepth,
                redactPaths);
        }

        // Analyze commands (scan, check-project, check-patches, diff-api):
        // resolve SPT_DIR (falling back to SPT5_DIR) on all analyze commands; resolve SPT4_DIR
        // fallback on scan, check-patches, and diff-api only when target SPT dir is active.
        spt5Dir ??= readEnv("SPT_DIR") ?? readEnv("SPT5_DIR");
        var isExplicitSpt4Dir = spt4Dir is not null;
        if (command is "scan" or "check-patches" or "diff-api" && !string.IsNullOrWhiteSpace(spt5Dir))
        {
            spt4Dir ??= readEnv("SPT4_DIR");
        }

        if (command == "diff-api" && string.IsNullOrWhiteSpace(spt5Dir))
        {
            throw new CliUsageException("Command 'diff-api' requires '--spt-dir <dir>' (or $env:SPT_DIR; alias --spt5-dir).");
        }

        if (ruleIds is not null && excludeRuleIds is not null)
        {
            throw new CliUsageException("Options '--rule' and '--exclude-rule' cannot be used together.");
        }

        if (isExplicitSpt4Dir && string.IsNullOrWhiteSpace(spt5Dir))
        {
            throw new CliUsageException(
                $"Option '--spt4-dir' on '{command}' requires '--spt-dir <dir>' (or $env:SPT_DIR; alias --spt5-dir).");
        }

        return new AnalyzeCliCommand(
            CommandName: command,
            Target: targetArg,
            Spt5Dir: spt5Dir,
            Format: resolvedFormat,
            FailOn: failOn,
            Full: full,
            OutputPath: outputPath,
            SarifPath: sarifPath,
            Certainties: certainties,
            RuleIds: ruleIds,
            Limit: limit,
            Spt4Dir: spt4Dir,
            IsExplicitSpt4Dir: isExplicitSpt4Dir,
            ExcludeRuleIds: excludeRuleIds,
            BaselinePath: baselinePath,
            RedactPaths: redactPaths);
    }

    public static bool IsKnownCommand(string? command) =>
        command is "scan" or "check-project" or "check-patches" or "diff-api" or "map-symbols" or "inspect" or "find" or "explain";

    private static bool LooksLikePathTarget(string token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.StartsWith('-'))
        {
            return false;
        }

        return token is "." or ".." ||
               token.Contains('/') ||
               token.Contains('\\') ||
               token.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) ||
               token.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase) ||
               token.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ||
               token.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
    }

    private static string QuoteIfWhitespace(string token) =>
        token.Any(char.IsWhiteSpace)
            ? $"\"{token.Replace("\"", "\\\"", StringComparison.Ordinal)}\""
            : token;

    internal static Func<string, string?> BuildHermeticEnvironmentReader(Func<string, string?>? customReader)
    {
        var raw = customReader ?? Environment.GetEnvironmentVariable;
        return key =>
        {
            if (string.Equals(raw("SPT_DOCTOR_SKIP_LOCAL_CORPUS"), "1", StringComparison.Ordinal))
            {
                return null;
            }

            var val = raw(key);
            return string.IsNullOrWhiteSpace(val) ? null : val.Trim();
        };
    }

    private static void SplitOptionToken(string token, out string optionName, out string? inlineValue)
    {
        var eqIndex = token.IndexOf('=', StringComparison.Ordinal);
        if (eqIndex > 0)
        {
            optionName = token[..eqIndex];
            inlineValue = token[(eqIndex + 1)..];
            return;
        }

        optionName = token;
        inlineValue = null;
    }

    private static bool IsKnownOptionToken(string token)
    {
        if (token == "--")
        {
            return true;
        }

        if (!token.StartsWith('-') || token.Length <= 1)
        {
            return false;
        }

        SplitOptionToken(token, out var name, out _);
        return name is "--spt4-dir"
            or "--spt-dir"
            or "--spt5-dir"
            or "-f"
            or "--format"
            or "-o"
            or "--out"
            or "--sarif"
            or "--full"
            or "--fail-on"
            or "--certainty"
            or "--rule"
            or "--exclude-rule"
            or "--baseline"
            or "--limit"
            or "--include-field-accessors"
            or "--members"
            or "--filter"
            or "--patchable-only"
            or "--caller-depth"
            or "--rva"
            or "--redact-paths"
            or "-h"
            or "--help"
            or "-v"
            or "--version";
    }

    private static string ConsumeRequiredOptionValue(
        IReadOnlyList<string> args,
        ref int index,
        string optionName,
        string? inlineValue,
        string expectedDescription)
    {
        string raw;
        if (inlineValue is not null)
        {
            raw = inlineValue;
            index++;
        }
        else
        {
            if (index + 1 >= args.Count || IsKnownOptionToken(args[index + 1]))
            {
                throw new CliUsageException($"Missing {expectedDescription} value after '{optionName}'.");
            }

            raw = args[index + 1];
            index += 2;
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new CliUsageException($"Option '{optionName}' requires a non-empty {expectedDescription} value.");
        }

        return raw.Trim();
    }

    private static ReportFormat ParseFormat(string command, bool isAnalyzeCommand, string rawFormat)
    {
        if (rawFormat.Equals("text", StringComparison.OrdinalIgnoreCase))
        {
            return ReportFormat.Text;
        }

        if (rawFormat.Equals("json", StringComparison.OrdinalIgnoreCase))
        {
            return ReportFormat.Json;
        }

        if (isAnalyzeCommand)
        {
            if (rawFormat.Equals("markdown", StringComparison.OrdinalIgnoreCase) ||
                rawFormat.Equals("md", StringComparison.OrdinalIgnoreCase))
            {
                return ReportFormat.Markdown;
            }

            if (rawFormat.Equals("sarif", StringComparison.OrdinalIgnoreCase))
            {
                return ReportFormat.Sarif;
            }

            throw new CliUsageException(
                $"Unsupported --format '{rawFormat}' for '{command}'. Expected 'text', 'markdown', 'json', or 'sarif'.");
        }

        throw new CliUsageException(
            $"Command '{command}' supports '--format text' or '--format json' (got '{rawFormat}').");
    }

    private static ReportFormat InferFormatFromOutputPath(string command, bool isAnalyzeCommand, string? outputPath)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            return ReportFormat.Text;
        }

        var ext = Path.GetExtension(outputPath.Trim());
        if (ext.Equals(".json", StringComparison.OrdinalIgnoreCase))
        {
            return ReportFormat.Json;
        }

        if (ext.Equals(".md", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".markdown", StringComparison.OrdinalIgnoreCase))
        {
            if (!isAnalyzeCommand)
            {
                throw new CliUsageException(
                    $"Command '{command}' supports only 'text' or 'json' output (cannot infer Markdown from '{outputPath}').");
            }

            return ReportFormat.Markdown;
        }

        if (ext.Equals(".sarif", StringComparison.OrdinalIgnoreCase))
        {
            if (!isAnalyzeCommand)
            {
                throw new CliUsageException(
                    $"Command '{command}' supports only 'text' or 'json' output (cannot infer SARIF from '{outputPath}').");
            }

            return ReportFormat.Sarif;
        }

        return ReportFormat.Text;
    }

    private static FailOnThreshold ParseFailOn(string rawFail)
    {
        if (rawFail.Equals("error", StringComparison.OrdinalIgnoreCase))
        {
            return FailOnThreshold.Error;
        }

        if (rawFail.Equals("warn", StringComparison.OrdinalIgnoreCase) ||
            rawFail.Equals("warning", StringComparison.OrdinalIgnoreCase))
        {
            return FailOnThreshold.Warn;
        }

        if (rawFail.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return FailOnThreshold.None;
        }

        throw new CliUsageException($"Unsupported --fail-on '{rawFail}'. Expected 'error', 'warn', or 'none'.");
    }

    private static void ParseCertainties(string rawCert, HashSet<DiagnosticCertainty> destination)
    {
        var parts = rawCert.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length == 0 || parts.Any(string.IsNullOrWhiteSpace))
        {
            throw new CliUsageException(
                $"Invalid --certainty '{rawCert}'. Expected ConfirmedTrap, ManualCheck, or ApiDiffHandoff.");
        }

        foreach (var part in parts)
        {
            if (part.Equals("ConfirmedTrap", StringComparison.OrdinalIgnoreCase))
            {
                destination.Add(DiagnosticCertainty.ConfirmedTrap);
            }
            else if (part.Equals("ManualCheck", StringComparison.OrdinalIgnoreCase))
            {
                destination.Add(DiagnosticCertainty.ManualCheck);
            }
            else if (part.Equals("ApiDiffHandoff", StringComparison.OrdinalIgnoreCase))
            {
                destination.Add(DiagnosticCertainty.ApiDiffHandoff);
            }
            else
            {
                throw new CliUsageException(
                    $"Unsupported --certainty '{part}'. Expected 'ConfirmedTrap', 'ManualCheck', or 'ApiDiffHandoff'.");
            }
        }
    }

    private static void ParseRuleIds(string rawRule, HashSet<string> destination, string optionName)
    {
        var parts = rawRule.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length == 0 || parts.Any(string.IsNullOrWhiteSpace))
        {
            throw new CliUsageException($"Option '{optionName}' requires one or more comma-separated rule IDs.");
        }

        foreach (var part in parts)
        {
            if (!RuleCatalog.TryGet(part, out var descriptor))
            {
                var didYouMean = FormatDidYouMeanRules(part);
                throw new CliUsageException(
                    $"Unknown rule ID '{part}' in '{optionName}'.{didYouMean} Run 'spt-il2cpp-doctor explain' to list valid rule IDs.");
            }

            destination.Add(descriptor.Id);
        }
    }

    private static string FormatDidYouMeanRules(string unknownToken)
    {
        var suggestions = RuleCatalog.SuggestSimilarRules(unknownToken, max: 5);
        return suggestions.Count > 0
            ? $" Did you mean: {string.Join(", ", suggestions)}?"
            : string.Empty;
    }
}
