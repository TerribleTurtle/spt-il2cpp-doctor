using System.Globalization;
using System.Text;
using System.Text.Json;
using SptIl2CppDoctor.Core.Models;

namespace SptIl2CppDoctor.Core.Formatting;

public static class ReportFormatter
{
    private const string SarifSchemaUrl = "https://json.schemastore.org/sarif-2.1.0.json";
    private const string ToolInformationUri = "https://github.com/TerribleTurtle/spt-il2cpp-doctor";

    public static void Format(DoctorReport report, ReportFormat format, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        switch (format)
        {
            case ReportFormat.Text:
                FormatText(report, writer);
                break;
            case ReportFormat.Json:
                writer.WriteLine(FormatJsonString(report));
                break;
            case ReportFormat.Sarif:
                writer.WriteLine(FormatSarifString(report));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported report format.");
        }
    }

    public static void Format(SymbolMappingReport report, ReportFormat format, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        switch (format)
        {
            case ReportFormat.Text:
                FormatSymbolText(report, writer);
                break;
            case ReportFormat.Json:
                writer.WriteLine(FormatSymbolJsonString(report));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(format), format, "map-symbols supports only Text and Json formats.");
        }
    }

    private static void FormatText(DoctorReport report, TextWriter writer)
    {
        writer.WriteLine($"spt-il2cpp-doctor v{report.ToolVersion} :: {report.Command}");
        writer.WriteLine($"Scanned assemblies: {report.ScannedAssemblies.Count}");
        writer.WriteLine(
            $"Capabilities: interop={report.Capabilities.InteropAssembliesLoaded}, " +
            $"refStubsOnly={report.Capabilities.ReferenceStubsOnly}, " +
            $"methodDb={report.Capabilities.MethodAddressDbLoaded}, " +
            $"pdata={report.Capabilities.PdataLoaded}");

        if (report.PatchResolution is { } pr)
        {
            var pct = (pr.ResolutionRate * 100.0).ToString("F1", CultureInfo.InvariantCulture);
            writer.WriteLine(
                $"Patch resolution: {pr.ResolvedPatches}/{pr.TotalPatches} ({pct}%), " +
                $"dynamic={pr.UnresolvedDynamicPatches}, missing={pr.MissingTargetPatches}, dbMatched={pr.MatchedMethodAddressDbPatches}");
        }

        writer.WriteLine(
            $"Summary: errors={report.ErrorCount}, warnings={report.WarningCount}, info={report.InfoCount} | " +
            $"ConfirmedTrap={report.ConfirmedTrapCount}, ManualCheck={report.ManualCheckCount}, ApiDiffHandoff={report.ApiDiffHandoffCount}");

        if (report.Diagnostics.Count == 0)
        {
            writer.WriteLine("No diagnostics reported.");
            return;
        }

        writer.WriteLine();
        foreach (var d in report.Diagnostics)
        {
            var source = FormatSymbol(d.SourceType, d.SourceMember);
            var target = FormatSymbol(d.TargetType, d.TargetMember, d.TargetAssembly);
            var context = BuildContextLabel(d.AssemblyName, source, target);
            writer.WriteLine($"[{d.Severity}][{d.Certainty}] {d.RuleId}: {d.Message} ({context})");
            if (!string.IsNullOrWhiteSpace(d.RecommendedFix))
            {
                writer.WriteLine($"  Fix: {d.RecommendedFix}");
            }
        }
    }

    private static string FormatJsonString(DoctorReport report)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("schemaVersion", report.SchemaVersion);
            writer.WriteString("toolVersion", report.ToolVersion);
            writer.WriteString("command", report.Command);

            writer.WriteStartArray("scannedAssemblies");
            foreach (var asm in report.ScannedAssemblies)
            {
                writer.WriteStringValue(asm);
            }
            writer.WriteEndArray();

            writer.WriteStartObject("capabilities");
            writer.WriteBoolean("interopAssembliesLoaded", report.Capabilities.InteropAssembliesLoaded);
            writer.WriteBoolean("referenceStubsOnly", report.Capabilities.ReferenceStubsOnly);
            writer.WriteBoolean("methodAddressDbLoaded", report.Capabilities.MethodAddressDbLoaded);
            writer.WriteBoolean("pdataLoaded", report.Capabilities.PdataLoaded);
            writer.WriteEndObject();

            if (report.PatchResolution is { } pr)
            {
                writer.WriteStartObject("patchResolution");
                writer.WriteNumber("totalPatches", pr.TotalPatches);
                writer.WriteNumber("resolvedPatches", pr.ResolvedPatches);
                writer.WriteNumber("unresolvedDynamicPatches", pr.UnresolvedDynamicPatches);
                writer.WriteNumber("missingTargetPatches", pr.MissingTargetPatches);
                writer.WriteNumber("matchedMethodAddressDbPatches", pr.MatchedMethodAddressDbPatches);
                writer.WriteNumber("resolutionRate", Math.Round(pr.ResolutionRate, 4));
                writer.WriteEndObject();
            }

            writer.WriteStartObject("summary");
            writer.WriteNumber("totalDiagnostics", report.TotalDiagnostics);
            writer.WriteNumber("errorCount", report.ErrorCount);
            writer.WriteNumber("warningCount", report.WarningCount);
            writer.WriteNumber("infoCount", report.InfoCount);
            writer.WriteNumber("confirmedTrapCount", report.ConfirmedTrapCount);
            writer.WriteNumber("manualCheckCount", report.ManualCheckCount);
            writer.WriteNumber("apiDiffHandoffCount", report.ApiDiffHandoffCount);
            writer.WriteEndObject();

            writer.WriteStartArray("diagnostics");
            foreach (var d in report.Diagnostics)
            {
                writer.WriteStartObject();
                writer.WriteString("ruleId", d.RuleId);
                writer.WriteString("severity", d.Severity.ToString());
                writer.WriteString("certainty", d.Certainty.ToString());
                writer.WriteString("message", d.Message);
                writer.WriteString("recommendedFix", d.RecommendedFix);
                writer.WriteString("assemblyName", d.AssemblyName);
                writer.WriteString("assemblyPath", d.AssemblyPath);
                writer.WriteString("sourceType", d.SourceType);
                writer.WriteString("sourceMember", d.SourceMember);
                writer.WriteString("targetAssembly", d.TargetAssembly);
                writer.WriteString("targetType", d.TargetType);
                writer.WriteString("targetMember", d.TargetMember);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static string FormatSarifString(DoctorReport report)
    {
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
            writer.WriteString("informationUri", ToolInformationUri);

            writer.WriteStartArray("rules");
            foreach (var rule in orderedRules)
            {
                writer.WriteStartObject();
                writer.WriteString("id", rule.Id);
                writer.WriteStartObject("shortDescription");
                writer.WriteString("text", rule.ShortDescription);
                writer.WriteEndObject();
                writer.WriteStartObject("defaultConfiguration");
                writer.WriteString("level", ToSarifLevel(rule.DefaultSeverity));
                writer.WriteEndObject();
                writer.WriteStartObject("properties");
                writer.WriteString("certainty", rule.DefaultCertainty.ToString());
                writer.WriteStartArray("tags");
                writer.WriteStringValue(rule.DefaultCertainty.ToString());
                writer.WriteEndArray();
                writer.WriteEndObject();
                writer.WriteEndObject();
            }
            writer.WriteEndArray(); // rules

            writer.WriteEndObject(); // driver
            writer.WriteEndObject(); // tool

            writer.WriteStartArray("invocations");
            writer.WriteStartObject();
            writer.WriteBoolean("executionSuccessful", true);
            writer.WriteStartObject("properties");
            writer.WriteString("command", report.Command);
            writer.WriteStartObject("capabilities");
            writer.WriteBoolean("interopAssembliesLoaded", report.Capabilities.InteropAssembliesLoaded);
            writer.WriteBoolean("referenceStubsOnly", report.Capabilities.ReferenceStubsOnly);
            writer.WriteBoolean("methodAddressDbLoaded", report.Capabilities.MethodAddressDbLoaded);
            writer.WriteBoolean("pdataLoaded", report.Capabilities.PdataLoaded);
            writer.WriteEndObject();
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

                writer.WriteStartObject("message");
                var fullMessage = string.IsNullOrWhiteSpace(d.RecommendedFix)
                    ? d.Message
                    : $"{d.Message} Fix: {d.RecommendedFix}";
                writer.WriteString("text", fullMessage);
                writer.WriteEndObject();

                writer.WriteStartArray("locations");
                writer.WriteStartObject();
                writer.WriteStartObject("physicalLocation");
                writer.WriteStartObject("artifactLocation");
                writer.WriteString("uri", NormalizeSarifUri(d.AssemblyPath));
                writer.WriteEndObject();
                writer.WriteEndObject();

                var logicalFqn = FormatSymbol(d.SourceType, d.SourceMember) ?? FormatSymbol(d.TargetType, d.TargetMember) ?? d.AssemblyName;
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

                writer.WriteStartObject("properties");
                writer.WriteString("certainty", d.Certainty.ToString());
                if (!string.IsNullOrWhiteSpace(d.RecommendedFix))
                {
                    writer.WriteString("recommendedFix", d.RecommendedFix);
                }
                if (FormatSymbol(d.SourceType, d.SourceMember) is { } srcSym)
                {
                    writer.WriteString("sourceSymbol", srcSym);
                }
                if (FormatSymbol(d.TargetType, d.TargetMember, d.TargetAssembly) is { } tgtSym)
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

    private static string NormalizeSarifUri(string path)
    {
        if (Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.IsFile)
        {
            return uri.AbsoluteUri;
        }

        return path.Replace('\\', '/');
    }

    private static string? FormatSymbol(string? typeName, string? memberName, string? assemblyName = null)
    {
        if (string.IsNullOrWhiteSpace(typeName) && string.IsNullOrWhiteSpace(memberName))
        {
            return assemblyName;
        }

        var core = string.IsNullOrWhiteSpace(memberName)
            ? typeName!
            : string.IsNullOrWhiteSpace(typeName)
                ? memberName
                : $"{typeName}.{memberName}";
        return string.IsNullOrWhiteSpace(assemblyName) ? core : $"[{assemblyName}]{core}";
    }

    private static string BuildContextLabel(string assemblyName, string? source, string? target)
    {
        if (source is not null && target is not null)
        {
            return $"{assemblyName} :: {source} -> {target}";
        }

        if (source is not null)
        {
            return $"{assemblyName} :: {source}";
        }

        if (target is not null)
        {
            return $"{assemblyName} -> {target}";
        }

        return assemblyName;
    }

    private static void FormatSymbolText(SymbolMappingReport report, TextWriter writer)
    {
        writer.WriteLine($"spt-il2cpp-doctor v{report.ToolVersion} :: {report.Command}");
        writer.WriteLine($"Query: {report.TargetQuery}");
        writer.WriteLine(
            $"Summary: total={report.TotalEntries} | High={report.HighCount}, Medium={report.MediumCount}, " +
            $"Ambiguous={report.AmbiguousCount}, Unmatched={report.UnmatchedCount}");

        if (report.Entries.Count == 0)
        {
            writer.WriteLine("No numbered or local-function symbols found to map.");
            return;
        }

        writer.WriteLine();
        foreach (var entry in report.Entries)
        {
            var anchorSpan = $"[{entry.LeftNeighborAnchor ?? "^"} .. {entry.RightNeighborAnchor ?? "$"}] (sharedAnchors={entry.SharedAnchorCount})";
            if (entry.BestMatch is { } best)
            {
                writer.WriteLine(
                    $"[{entry.Confidence}] {entry.QuerySymbol} -> [{best.TargetAssembly}]{best.TargetType}.{best.TargetMethod} " +
                    $"(score={best.Score.ToString("F1", CultureInfo.InvariantCulture)}, window={anchorSpan})");
                writer.WriteLine($"  5.0 sig: {best.Signature}");
            }
            else
            {
                writer.WriteLine($"[{entry.Confidence}] {entry.QuerySymbol} -> <no deterministic single match> (window={anchorSpan})");
            }

            if (entry.Confidence == SymbolConfidenceBand.Ambiguous || entry.Candidates.Count > 1)
            {
                foreach (var cand in entry.Candidates)
                {
                    var pdmTag = cand.IsPdmLocalFunction ? " [PDM]" : string.Empty;
                    var inlinedTag = cand.IsInlined ? " [InlinedInto]" : string.Empty;
                    writer.WriteLine(
                        $"  Candidate: [{cand.TargetAssembly}]{cand.TargetType}.{cand.TargetMethod} " +
                        $"(score={cand.Score.ToString("F1", CultureInfo.InvariantCulture)}){pdmTag}{inlinedTag} :: {cand.Signature}");
                }
            }

            if (!string.IsNullOrWhiteSpace(entry.Notes))
            {
                writer.WriteLine($"  Note: {entry.Notes}");
            }
        }
    }

    private static string FormatSymbolJsonString(SymbolMappingReport report)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("schemaVersion", report.SchemaVersion);
            writer.WriteString("toolVersion", report.ToolVersion);
            writer.WriteString("command", report.Command);
            writer.WriteString("query", report.TargetQuery);

            writer.WriteStartObject("summary");
            writer.WriteNumber("totalEntries", report.TotalEntries);
            writer.WriteNumber("highCount", report.HighCount);
            writer.WriteNumber("mediumCount", report.MediumCount);
            writer.WriteNumber("ambiguousCount", report.AmbiguousCount);
            writer.WriteNumber("unmatchedCount", report.UnmatchedCount);
            writer.WriteEndObject();

            writer.WriteStartArray("entries");
            foreach (var entry in report.Entries)
            {
                writer.WriteStartObject();
                writer.WriteString("querySymbol", entry.QuerySymbol);
                writer.WriteString("sourceType", entry.SourceType);
                writer.WriteString("sourceMethod", entry.SourceMethod);
                writer.WriteString("sourceSignature", entry.SourceSignature);
                writer.WriteString("leftNeighborAnchor", entry.LeftNeighborAnchor);
                writer.WriteString("rightNeighborAnchor", entry.RightNeighborAnchor);
                writer.WriteNumber("sharedAnchorCount", entry.SharedAnchorCount);
                writer.WriteString("confidence", entry.Confidence.ToString());

                if (entry.BestMatch is { } best)
                {
                    writer.WritePropertyName("bestMatch");
                    WriteSymbolCandidateJson(writer, best);
                }
                else
                {
                    writer.WriteNull("bestMatch");
                }

                writer.WriteStartArray("candidates");
                foreach (var cand in entry.Candidates)
                {
                    WriteSymbolCandidateJson(writer, cand);
                }
                writer.WriteEndArray();

                writer.WriteString("notes", entry.Notes);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void WriteSymbolCandidateJson(Utf8JsonWriter writer, SymbolCandidateMatch cand)
    {
        writer.WriteStartObject();
        writer.WriteString("targetAssembly", cand.TargetAssembly);
        writer.WriteString("targetType", cand.TargetType);
        writer.WriteString("targetMethod", cand.TargetMethod);
        writer.WriteString("signature", cand.Signature);
        writer.WriteNumber("score", Math.Round(cand.Score, 2));
        writer.WriteBoolean("isPdmLocalFunction", cand.IsPdmLocalFunction);
        writer.WriteString("obfuscatedNativeName", cand.ObfuscatedNativeName);
        writer.WriteBoolean("isInlined", cand.IsInlined);
        if (cand.CallerCount.HasValue)
        {
            writer.WriteNumber("callerCount", cand.CallerCount.Value);
        }
        else
        {
            writer.WriteNull("callerCount");
        }
        writer.WriteEndObject();
    }
}
