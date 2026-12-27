using System.Globalization;
using System.Text;
using System.Text.Json;
using SptIl2CppDoctor.Core.Models;

namespace SptIl2CppDoctor.Core.Formatting;

public static class SymbolReportRenderer
{
    private const string AnsiReset = "\u001b[0m";
    private const string AnsiBold = "\u001b[1m";
    private const string AnsiRed = "\u001b[31m";
    private const string AnsiGreen = "\u001b[32m";
    private const string AnsiYellow = "\u001b[33m";
    private const string AnsiCyan = "\u001b[36m";

    public static void RenderText(
        SymbolMappingReport report,
        TextWriter writer,
        bool? useAnsi = null,
        PathRedactor? redactor = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        var ansi = useAnsi ?? TextReportRenderer.ShouldUseAnsiColor(writer);

        writer.WriteLine(Style($"spt-il2cpp-doctor v{report.ToolVersion} :: {report.Command}", AnsiBold, ansi));
        var displayQuery = FormatTargetQuery(report.TargetQuery, redactor);
        writer.WriteLine($"Query: {displayQuery}");
        writer.WriteLine(
            $"Summary: total={report.TotalEntries} | High={report.HighCount}, Medium={report.MediumCount}, " +
            $"Ambiguous={report.AmbiguousCount}, Unmatched={report.UnmatchedCount}");

        if (report.Entries.Count == 0)
        {
            writer.WriteLine("No numbered or local-function symbols found to map.");
            return;
        }

        writer.WriteLine();
        for (var entryIndex = 0; entryIndex < report.Entries.Count; entryIndex++)
        {
            if (entryIndex > 0)
            {
                writer.WriteLine();
            }

            var entry = report.Entries[entryIndex];
            var confTag = Style($"[{entry.Confidence}]", GetConfidenceAnsiColor(entry.Confidence), ansi);
            var anchorSpan = $"[{entry.LeftNeighborAnchor ?? "^"} .. {entry.RightNeighborAnchor ?? "$"}] (sharedAnchors={entry.SharedAnchorCount})";
            if (entry.BestMatch is { } best)
            {
                writer.WriteLine(
                    $"{confTag} {entry.QuerySymbol} -> [{best.TargetAssembly}]{best.TargetType}.{best.TargetMethod} " +
                    $"(score={best.Score.ToString("F1", CultureInfo.InvariantCulture)}, window={anchorSpan})");
                writer.WriteLine($"  5.0 sig: {best.Signature}");
            }
            else
            {
                writer.WriteLine($"{confTag} {entry.QuerySymbol} -> <no deterministic single match> (window={anchorSpan})");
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
                var displayEntryNotes = redactor is not null ? redactor.RedactText(entry.Notes) : entry.Notes;
                writer.WriteLine($"  Note: {displayEntryNotes}");
            }
        }

        if (BuildActionableNextFooter(report) is { } nextAction)
        {
            writer.WriteLine();
            writer.WriteLine($"{Style("Next:", AnsiCyan, ansi)} {nextAction}");
        }
    }

    private static string? BuildActionableNextFooter(SymbolMappingReport report)
    {
        if (report.Entries.Count == 0)
        {
            return null;
        }

        var hasCandidates = report.Entries.Any(static e => e.BestMatch is not null || e.Candidates.Count > 0);
        if (hasCandidates)
        {
            return "Verify mapped SPT 5.0 targets with 'spt-il2cpp-doctor inspect <Type.Method> --spt-dir <SPT root>' before patching.";
        }

        return "Run 'spt-il2cpp-doctor find <keyword> --spt-dir <SPT root>' to search renamed SPT 5.0 types manually.";
    }

    private static string FormatTargetQuery(string query, PathRedactor? redactor)
    {
        if (redactor is null || string.IsNullOrWhiteSpace(query))
        {
            return query;
        }

        var normalized = ReportFormatter.NormalizeSlashPath(query);
        return ReportFormatter.IsRootedCrossPlatformPath(normalized)
            ? redactor.RedactPath(query, preserveDllSuffix: query.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            : redactor.RedactText(query);
    }

    private static string Style(string text, string ansiCode, bool enabled) =>
        enabled ? $"{ansiCode}{text}{AnsiReset}" : text;

    private static string GetConfidenceAnsiColor(SymbolConfidenceBand confidence) =>
        confidence switch
        {
            SymbolConfidenceBand.High => AnsiGreen,
            SymbolConfidenceBand.Medium or SymbolConfidenceBand.Ambiguous => AnsiYellow,
            _ => AnsiRed,
        };

    public static void RenderJson(SymbolMappingReport report, TextWriter writer, PathRedactor? redactor = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine(RenderJsonToString(report, redactor));
    }

    private static string RenderJsonToString(SymbolMappingReport report, PathRedactor? redactor)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", report.SchemaVersion);
            writer.WriteString("toolVersion", report.ToolVersion);
            writer.WriteString("command", report.Command);
            writer.WriteString("query", FormatTargetQuery(report.TargetQuery, redactor));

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

                writer.WriteString("notes", redactor is not null ? redactor.RedactText(entry.Notes) : entry.Notes);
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
