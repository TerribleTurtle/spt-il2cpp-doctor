using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SptIl2CppDoctor.Core.Models;

namespace SptIl2CppDoctor.Core.Formatting;

public static class SarifReportRenderer
{
    private const string SarifSchemaUrl = "https://json.schemastore.org/sarif-2.1.0.json";
    private const string SrcRootBaseId = "%SRCROOT%";

    public static void Render(
        DoctorReport report,
        TextWriter writer,
        string? baseDirectory = null,
        PathRedactor? redactor = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine(RenderToString(report, baseDirectory, redactor));
    }

    private static string RenderToString(DoctorReport report, string? baseDirectory, PathRedactor? redactor)
    {
        var normalizedRoot = ReportFormatter.ResolveEffectiveRootDirectory(report, baseDirectory);
        var srcRootFileUri = BuildDirectoryFileUri(normalizedRoot);

        var orderedRules = new List<RuleDescriptor>();
        var ruleIndexById = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var diag in report.Diagnostics)
        {
            if (!ruleIndexById.ContainsKey(diag.RuleId))
            {
                ruleIndexById[diag.RuleId] = orderedRules.Count;
                orderedRules.Add(RuleCatalog.GetOrCreate(diag.RuleId, diag.Severity, diag.Certainty));
            }
        }

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("$schema", SarifSchemaUrl);
            writer.WriteString("version", "2.1.0");

            writer.WriteStartArray("runs");
            writer.WriteStartObject();

            writer.WriteStartObject("tool");
            writer.WriteStartObject("driver");
            writer.WriteString("name", "spt-il2cpp-doctor");
            writer.WriteString("version", report.ToolVersion);
            writer.WriteString("informationUri", SchemaConstants.ToolInformationUri);

            writer.WriteStartArray("rules");
            foreach (var rule in orderedRules)
            {
                writer.WriteStartObject();
                writer.WriteString("id", rule.Id);
                writer.WriteStartObject("shortDescription");
                writer.WriteString("text", rule.ShortDescription);
                writer.WriteEndObject();

                if (!string.IsNullOrWhiteSpace(rule.HelpUri))
                {
                    writer.WriteString("helpUri", rule.HelpUri);
                }

                if (!string.IsNullOrWhiteSpace(rule.DefaultRecommendedFix))
                {
                    writer.WriteStartObject("help");
                    writer.WriteString("text", BuildRuleHelpText(rule));
                    writer.WriteString("markdown", BuildRuleHelpMarkdown(rule));
                    writer.WriteEndObject();
                }

                writer.WriteStartObject("defaultConfiguration");
                writer.WriteString("level", ToSarifLevel(rule.DefaultSeverity));
                writer.WriteEndObject();

                writer.WriteStartObject("properties");
                writer.WriteString("category", rule.Category);
                writer.WriteString("certainty", rule.DefaultCertainty.ToString());
                writer.WriteStartArray("tags");
                writer.WriteStringValue(rule.DefaultCertainty.ToString());
                writer.WriteStringValue(rule.Category);
                writer.WriteEndArray();
                writer.WriteEndObject();

                writer.WriteEndObject();
            }
            writer.WriteEndArray(); // rules

            writer.WriteEndObject(); // driver
            writer.WriteEndObject(); // tool

            if (redactor is null)
            {
                writer.WriteStartObject("originalUriBaseIds");
                writer.WriteStartObject(SrcRootBaseId);
                writer.WriteString("uri", srcRootFileUri);
                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            writer.WriteStartArray("invocations");
            writer.WriteStartObject();
            writer.WriteBoolean("executionSuccessful", true);
            writer.WriteStartObject("properties");
            writer.WriteString("command", report.Command);
            writer.WriteString("checkScopeState", report.GetCheckScopeState().ToString());
            writer.WriteNumber("suppressedInSourceCount", report.SuppressedInSourceCount);
            writer.WriteNumber("filteredOutDiagnostics", report.FilteredOutDiagnostics);
            writer.WriteStartObject("capabilities");
            writer.WriteBoolean("interopAssembliesLoaded", report.Capabilities.InteropAssembliesLoaded);
            writer.WriteBoolean("referenceStubsOnly", report.Capabilities.ReferenceStubsOnly);
            writer.WriteBoolean("methodAddressDbLoaded", report.Capabilities.MethodAddressDbLoaded);
            writer.WriteBoolean("pdataLoaded", report.Capabilities.PdataLoaded);
            writer.WriteEndObject();
            writer.WriteStartArray("upstreamBaselineDrift");
            if (report.UpstreamBaseline is { HasDrift: true } drift)
            {
                foreach (var c in drift.DriftedComponents)
                {
                    writer.WriteStartObject();
                    writer.WriteString("packageId", c.PackageId);
                    writer.WriteString("localRelativePath", c.LocalRelativePath);
                    writer.WriteString("baselineVersion", c.BaselineVersion);
                    writer.WriteString("localVersion", c.LocalVersion);
                    writer.WriteString("relation", c.Relation.ToString());
                    writer.WriteEndObject();
                }
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndArray(); // invocations

            writer.WriteStartArray("results");
            foreach (var d in report.Diagnostics)
            {
                writer.WriteStartObject();
                writer.WriteString("ruleId", d.RuleId);
                writer.WriteNumber("ruleIndex", ruleIndexById[d.RuleId]);
                writer.WriteString("level", ToSarifLevel(d.Severity));

                var rawPhysicalPath = d.FilePath ?? d.AssemblyPath;
                var fingerprintPathKey = ResolveFingerprintAndArtifactLocation(
                    rawPhysicalPath,
                    normalizedRoot,
                    out var sarifArtifactUri,
                    out var useSrcRootBaseId);

                // Compute partialFingerprints from UNREDACTED diagnostics before applying render-time redaction
                var fingerprint = ComputePrimaryLocationFingerprint(d, fingerprintPathKey, normalizedRoot);

                var renderedMessage = redactor is not null ? redactor.RedactText(d.Message) : d.Message;
                var renderedFix = d.RecommendedFix is not null && redactor is not null
                    ? redactor.RedactText(d.RecommendedFix)
                    : d.RecommendedFix;

                writer.WriteStartObject("message");
                var fullMessage = string.IsNullOrWhiteSpace(renderedFix)
                    ? renderedMessage
                    : $"{renderedMessage} Fix: {renderedFix}";
                writer.WriteString("text", fullMessage);
                writer.WriteEndObject();

                var emittedUri = sarifArtifactUri;
                var emitBaseId = useSrcRootBaseId;
                if (redactor is not null)
                {
                    emitBaseId = false;
                    if (!string.IsNullOrWhiteSpace(rawPhysicalPath))
                    {
                        emittedUri = redactor.TryGetWorkspaceRelativeUri(rawPhysicalPath, out var workspaceRelativeUri)
                            ? workspaceRelativeUri
                            : redactor.RedactUriSafePath(rawPhysicalPath);
                    }
                }

                writer.WriteStartArray("locations");
                writer.WriteStartObject();

                if (!string.IsNullOrEmpty(emittedUri))
                {
                    writer.WriteStartObject("physicalLocation");
                    writer.WriteStartObject("artifactLocation");
                    writer.WriteString("uri", emittedUri);
                    if (emitBaseId)
                    {
                        writer.WriteString("uriBaseId", SrcRootBaseId);
                    }
                    writer.WriteEndObject();

                    if (d.Line is { } startLine and >= 1)
                    {
                        writer.WriteStartObject("region");
                        writer.WriteNumber("startLine", startLine);
                        if (d.Column is { } startCol and >= 1)
                        {
                            writer.WriteNumber("startColumn", startCol);
                        }
                        if (d.EndLine is { } endLine and >= 1)
                        {
                            writer.WriteNumber("endLine", Math.Max(startLine, endLine));
                        }
                        writer.WriteEndObject();
                    }

                    writer.WriteEndObject(); // physicalLocation
                }

                var logicalFqn = ReportFormatter.FormatSymbol(d.SourceType, d.SourceMember)
                                 ?? ReportFormatter.FormatSymbol(d.TargetType, d.TargetMember)
                                 ?? d.AssemblyName;
                var logicalKind = !string.IsNullOrWhiteSpace(d.SourceMember) || !string.IsNullOrWhiteSpace(d.TargetMember)
                    ? "member"
                    : !string.IsNullOrWhiteSpace(d.SourceType) || !string.IsNullOrWhiteSpace(d.TargetType)
                        ? "type"
                        : "module";
                writer.WriteStartArray("logicalLocations");
                writer.WriteStartObject();
                writer.WriteString("name", d.SourceMember ?? d.SourceType ?? d.TargetMember ?? d.TargetType ?? d.AssemblyName);
                writer.WriteString("fullyQualifiedName", logicalFqn);
                writer.WriteString("kind", logicalKind);
                writer.WriteEndObject();
                writer.WriteEndArray();

                writer.WriteEndObject();
                writer.WriteEndArray(); // locations

                writer.WriteStartObject("partialFingerprints");
                writer.WriteString("primaryLocationLineHash", fingerprint);
                writer.WriteEndObject();

                writer.WriteStartObject("properties");
                writer.WriteString("category", d.Category);
                writer.WriteString("certainty", d.Certainty.ToString());
                if (!string.IsNullOrWhiteSpace(renderedFix))
                {
                    writer.WriteString("recommendedFix", renderedFix);
                }
                if (ReportFormatter.FormatSymbol(d.SourceType, d.SourceMember) is { } srcSym)
                {
                    writer.WriteString("sourceSymbol", srcSym);
                }
                if (ReportFormatter.FormatSymbol(d.TargetType, d.TargetMember, d.TargetAssembly) is { } tgtSym)
                {
                    writer.WriteString("targetSymbol", tgtSym);
                }
                writer.WriteEndObject();

                writer.WriteEndObject();
            }
            writer.WriteEndArray(); // results

            writer.WriteEndObject(); // run
            writer.WriteEndArray(); // runs
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static string ToSarifLevel(DiagnosticSeverity severity) =>
        severity switch
        {
            DiagnosticSeverity.Error => "error",
            DiagnosticSeverity.Warning => "warning",
            _ => "note",
        };

    private static string BuildRuleHelpText(RuleDescriptor rule)
    {
        var sb = new StringBuilder();
        sb.Append("Recommended fix: ").Append(rule.DefaultRecommendedFix);
        if (!string.IsNullOrWhiteSpace(rule.BeforeSnippet) && !string.IsNullOrWhiteSpace(rule.AfterSnippet))
        {
            sb.Append("\nBefore:\n").Append(rule.BeforeSnippet);
            sb.Append("\nAfter:\n").Append(rule.AfterSnippet);
        }

        return sb.ToString();
    }

    private static string BuildRuleHelpMarkdown(RuleDescriptor rule)
    {
        var sb = new StringBuilder();
        sb.Append("**Recommended fix:** ").Append(rule.DefaultRecommendedFix);
        if (!string.IsNullOrWhiteSpace(rule.BeforeSnippet) && !string.IsNullOrWhiteSpace(rule.AfterSnippet))
        {
            var fenceLang = rule.BeforeSnippet.TrimStart().StartsWith('<') ? "xml" : "csharp";
            sb.Append("\n\n**Before:**\n```").Append(fenceLang).Append('\n').Append(rule.BeforeSnippet).Append("\n```");
            sb.Append("\n\n**After:**\n```").Append(fenceLang).Append('\n').Append(rule.AfterSnippet).Append("\n```");
        }

        return sb.ToString();
    }

    private static string ResolveFingerprintAndArtifactLocation(
        string? rawPath,
        string normalizedRoot,
        out string sarifArtifactUri,
        out bool useSrcRootBaseId)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            sarifArtifactUri = string.Empty;
            useSrcRootBaseId = false;
            return string.Empty;
        }

        if (ReportFormatter.TryGetRelativeForwardSlashPath(rawPath, normalizedRoot, out var relative))
        {
            sarifArtifactUri = EscapeRelativePathSegments(relative);
            useSrcRootBaseId = true;
            return relative;
        }

        var normalized = ReportFormatter.NormalizeSlashPath(rawPath);
        useSrcRootBaseId = false;
        sarifArtifactUri = ReportFormatter.IsRootedCrossPlatformPath(normalized)
            ? BuildFileUriFromNormalizedRootedPath(normalized, trailingSlash: false)
            : EscapeRelativePathSegments(normalized);

        var lastSlash = normalized.LastIndexOf('/');
        return lastSlash >= 0 && lastSlash + 1 < normalized.Length
            ? normalized[(lastSlash + 1)..]
            : normalized;
    }

    private static string BuildDirectoryFileUri(string normalizedRootDir) =>
        ReportFormatter.IsRootedCrossPlatformPath(normalizedRootDir)
            ? BuildFileUriFromNormalizedRootedPath(normalizedRootDir, trailingSlash: true)
            : BuildFileUriFromNormalizedRootedPath(ReportFormatter.NormalizeSlashPath(Directory.GetCurrentDirectory()), trailingSlash: true);

    private static string BuildFileUriFromNormalizedRootedPath(string normalizedPath, bool trailingSlash)
    {
        if (ReportFormatter.IsWindowsDrivePath(normalizedPath))
        {
            var driveLetter = char.ToUpperInvariant(normalizedPath[0]);
            var rest = normalizedPath.Length > 2 ? normalizedPath[2..].Trim('/') : string.Empty;
            if (string.IsNullOrEmpty(rest))
            {
                return $"file:///{driveLetter}:/";
            }

            var escaped = EscapeRelativePathSegments(rest);
            return trailingSlash
                ? $"file:///{driveLetter}:/{escaped}/"
                : $"file:///{driveLetter}:/{escaped}";
        }

        var posixRest = normalizedPath.Trim('/');
        if (string.IsNullOrEmpty(posixRest))
        {
            return "file:///";
        }

        var escapedPosix = EscapeRelativePathSegments(posixRest);
        return trailingSlash
            ? $"file:///{escapedPosix}/"
            : $"file:///{escapedPosix}";
    }

    private static string EscapeRelativePathSegments(string forwardSlashPath) =>
        string.Join(
            '/',
            forwardSlashPath
                .Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Select(Uri.EscapeDataString));

    private static string ComputePrimaryLocationFingerprint(
        DoctorDiagnostic d,
        string relativeOrFileKey,
        string normalizedRoot)
    {
        var normalizedMsg = StripRootFromText(d.Message, normalizedRoot);
        var payload = string.Create(
            CultureInfo.InvariantCulture,
            $"{d.RuleId}\n{relativeOrFileKey}\n{d.Line}\n{d.Column}\n{d.EndLine}\n" +
            $"{d.SourceType}\n{d.SourceMember}\n{d.TargetAssembly}\n{d.TargetType}\n{d.TargetMember}\n{normalizedMsg}");
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexStringLower(digest)[..32];
    }

    private static string StripRootFromText(string text, string normalizedRoot)
    {
        var slashNormalized = text.Replace('\\', '/');
        if (string.IsNullOrWhiteSpace(normalizedRoot))
        {
            return slashNormalized;
        }

        var prefix = normalizedRoot.EndsWith('/') ? normalizedRoot : $"{normalizedRoot}/";
        return slashNormalized
            .Replace(prefix, string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace(normalizedRoot, string.Empty, StringComparison.OrdinalIgnoreCase);
    }
}
