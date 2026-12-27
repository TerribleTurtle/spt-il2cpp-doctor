using System.Text.Json;
using SptIl2CppDoctor.Core.Formatting;
using SptIl2CppDoctor.Core.Models;

namespace SptIl2CppDoctor.Core.Analysis;

public sealed class BaselineSnapshot
{
    internal BaselineSnapshot(Dictionary<string, int> keyCounts, int totalEntries)
    {
        KeyCounts = keyCounts;
        TotalEntries = totalEntries;
    }

    internal Dictionary<string, int> KeyCounts { get; }
    public int TotalEntries { get; }
}

public static class BaselineFilter
{
    private const char KeySeparator = '\u001F';

    public static BaselineSnapshot LoadFromFile(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException($"Baseline file does not exist: '{filePath}'.", filePath);
        }

        var jsonText = File.ReadAllText(filePath);
        return Parse(jsonText, filePath);
    }

    public static BaselineSnapshot Parse(string jsonText, string? sourceLabel = null)
    {
        ArgumentNullException.ThrowIfNull(jsonText);
        var label = string.IsNullOrWhiteSpace(sourceLabel) ? "baseline JSON" : $"'{sourceLabel}'";

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(jsonText);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Invalid JSON in {label}: {ex.Message}", ex);
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException($"Baseline {label} must be a doctor-report v1 JSON object.");
            }

            if (!root.TryGetProperty("schemaVersion", out var schemaProp) ||
                schemaProp.ValueKind != JsonValueKind.Number ||
                !schemaProp.TryGetInt32(out var schemaVersion) ||
                schemaVersion != SchemaConstants.CurrentSchemaVersion)
            {
                throw new InvalidDataException(
                    $"Baseline {label} must have integer schemaVersion == {SchemaConstants.CurrentSchemaVersion}.");
            }

            if (root.TryGetProperty("summary", out var summaryProp) &&
                summaryProp.ValueKind != JsonValueKind.Null)
            {
                if (summaryProp.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidDataException($"Baseline {label} has an invalid 'summary' object.");
                }

                if (summaryProp.TryGetProperty("omittedDiagnostics", out var omittedProp))
                {
                    if (omittedProp.ValueKind != JsonValueKind.Number ||
                        !omittedProp.TryGetInt32(out var omitted) ||
                        omitted < 0)
                    {
                        throw new InvalidDataException(
                            $"Baseline {label} has an invalid 'summary.omittedDiagnostics' value (expected non-negative integer 0).");
                    }

                    if (omitted > 0)
                    {
                        throw new InvalidDataException(
                            $"Baseline {label} is incomplete (summary.omittedDiagnostics == {omitted}; generated with --limit). Regenerate the baseline without --limit.");
                    }
                }
            }

            if (!root.TryGetProperty("diagnostics", out var diagsProp) ||
                diagsProp.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException($"Baseline {label} is missing a valid 'diagnostics' array.");
            }

            var candidatePaths = new List<string>();
            if (root.TryGetProperty("scannedAssemblies", out var scannedProp) &&
                scannedProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in scannedProp.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String && item.GetString() is { } s && !string.IsNullOrWhiteSpace(s))
                    {
                        candidatePaths.Add(s);
                    }
                }
            }

            var rawDiagnostics = new List<ParsedBaselineDiagnostic>();
            foreach (var elem in diagsProp.EnumerateArray())
            {
                if (elem.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidDataException($"Baseline {label} contains a non-object entry in 'diagnostics'.");
                }

                var ruleId = ReadOptionalString(elem, "ruleId");
                if (string.IsNullOrWhiteSpace(ruleId))
                {
                    throw new InvalidDataException($"Baseline {label} contains a diagnostic missing 'ruleId'.");
                }

                var filePath = ReadOptionalString(elem, "filePath");
                var assemblyPath = ReadOptionalString(elem, "assemblyPath");
                var candidatePath = filePath ?? assemblyPath;
                if (!string.IsNullOrWhiteSpace(candidatePath))
                {
                    candidatePaths.Add(candidatePath);
                }

                rawDiagnostics.Add(new ParsedBaselineDiagnostic(
                    RuleId: ruleId,
                    FilePath: filePath,
                    AssemblyName: ReadOptionalString(elem, "assemblyName"),
                    SourceType: ReadOptionalString(elem, "sourceType"),
                    SourceMember: ReadOptionalString(elem, "sourceMember"),
                    TargetAssembly: ReadOptionalString(elem, "targetAssembly"),
                    TargetType: ReadOptionalString(elem, "targetType"),
                    TargetMember: ReadOptionalString(elem, "targetMember")));
            }

            var baselineRoot = ReportFormatter.ResolveEffectiveRootDirectoryFromPaths(
                candidatePaths,
                explicitBaseDirectory: null,
                preferCurrentWorkingDirectory: false);
            var keyCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var d in rawDiagnostics)
            {
                var key = BuildKey(
                    d.RuleId,
                    NormalizePortableFilePath(d.FilePath, baselineRoot),
                    d.AssemblyName,
                    d.SourceType,
                    d.SourceMember,
                    d.TargetAssembly,
                    d.TargetType,
                    d.TargetMember);
                keyCounts[key] = keyCounts.TryGetValue(key, out var existing) ? existing + 1 : 1;
            }

            return new BaselineSnapshot(keyCounts, rawDiagnostics.Count);
        }
    }

    public static DoctorReport Apply(
        DoctorReport report,
        BaselineSnapshot baseline,
        string? baseDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(baseline);

        if (report.Diagnostics.Count == 0 || baseline.TotalEntries == 0)
        {
            return report;
        }

        var currentCandidatePaths = new List<string>(report.ScannedAssemblies.Count + report.Diagnostics.Count);
        foreach (var scanned in report.ScannedAssemblies)
        {
            if (!string.IsNullOrWhiteSpace(scanned))
            {
                currentCandidatePaths.Add(scanned);
            }
        }

        foreach (var d in report.Diagnostics)
        {
            var p = d.FilePath ?? d.AssemblyPath;
            if (!string.IsNullOrWhiteSpace(p))
            {
                currentCandidatePaths.Add(p);
            }
        }

        var effectiveRoot = ReportFormatter.ResolveEffectiveRootDirectoryFromPaths(
            currentCandidatePaths,
            explicitBaseDirectory: baseDirectory,
            preferCurrentWorkingDirectory: false);
        var remainingCounts = new Dictionary<string, int>(baseline.KeyCounts, StringComparer.Ordinal);
        var kept = new List<DoctorDiagnostic>(report.Diagnostics.Count);
        var baselined = 0;

        foreach (var d in report.Diagnostics)
        {
            var key = BuildKey(
                d.RuleId,
                NormalizePortableFilePath(d.FilePath, effectiveRoot),
                d.AssemblyName,
                d.SourceType,
                d.SourceMember,
                d.TargetAssembly,
                d.TargetType,
                d.TargetMember);

            if (remainingCounts.TryGetValue(key, out var available) && available > 0)
            {
                remainingCounts[key] = available - 1;
                baselined++;
            }
            else
            {
                kept.Add(d);
            }
        }

        return baselined == 0
            ? report
            : report.WithBaselineApplied(kept, baselined);
    }

    internal static string NormalizePortableFilePath(string? rawFilePath, string normalizedRootDir)
    {
        if (string.IsNullOrWhiteSpace(rawFilePath))
        {
            return string.Empty;
        }

        var normalized = ReportFormatter.NormalizeSlashPath(rawFilePath);
        if (normalized.StartsWith("<WORKSPACE>/", StringComparison.OrdinalIgnoreCase))
        {
            return normalized["<WORKSPACE>/".Length..];
        }

        if (normalized.StartsWith("WORKSPACE/", StringComparison.OrdinalIgnoreCase))
        {
            return normalized["WORKSPACE/".Length..];
        }

        if (ReportFormatter.TryGetRelativeForwardSlashPath(rawFilePath, normalizedRootDir, out var relative))
        {
            return relative;
        }

        var lastSlash = normalized.LastIndexOf('/');
        return lastSlash >= 0 && lastSlash + 1 < normalized.Length
            ? normalized[(lastSlash + 1)..]
            : normalized;
    }

    internal static string BuildKey(
        string ruleId,
        string normalizedFilePathOrLeaf,
        string? assemblyName,
        string? sourceType,
        string? sourceMember,
        string? targetAssembly,
        string? targetType,
        string? targetMember) =>
        string.Join(
            KeySeparator,
            ruleId.Trim(),
            normalizedFilePathOrLeaf,
            assemblyName?.Trim() ?? string.Empty,
            sourceType?.Trim() ?? string.Empty,
            sourceMember?.Trim() ?? string.Empty,
            targetAssembly?.Trim() ?? string.Empty,
            targetType?.Trim() ?? string.Empty,
            targetMember?.Trim() ?? string.Empty);

    private static string? ReadOptionalString(JsonElement obj, string propertyName) =>
        obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private sealed record ParsedBaselineDiagnostic(
        string RuleId,
        string? FilePath,
        string? AssemblyName,
        string? SourceType,
        string? SourceMember,
        string? TargetAssembly,
        string? TargetType,
        string? TargetMember);
}
