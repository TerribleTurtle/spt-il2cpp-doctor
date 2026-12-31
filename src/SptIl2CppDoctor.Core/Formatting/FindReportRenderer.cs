using System.Globalization;
using System.Text;
using System.Text.Json;
using SptIl2CppDoctor.Core.Models;

namespace SptIl2CppDoctor.Core.Formatting;

public static class FindReportRenderer
{
    private const string AnsiReset = "\u001b[0m";
    private const string AnsiBold = "\u001b[1m";
    private const string AnsiRed = "\u001b[31m";
    private const string AnsiGreen = "\u001b[32m";
    private const string AnsiYellow = "\u001b[33m";
    private const string AnsiCyan = "\u001b[36m";

    public static void Render(
        FindReport report,
        ReportFormat format,
        TextWriter writer,
        bool? useAnsi = null,
        PathRedactor? redactor = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        switch (format)
        {
            case ReportFormat.Text:
                RenderText(report, writer, useAnsi, redactor);
                break;
            case ReportFormat.Json:
                RenderJson(report, writer, redactor);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(format), format, "find supports only Text and Json formats.");
        }
    }

    public static void RenderText(
        FindReport report,
        TextWriter writer,
        bool? useAnsi = null,
        PathRedactor? redactor = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        var ansi = useAnsi ?? TextReportRenderer.ShouldUseAnsiColor(writer);
        var displayQuery = redactor is not null ? redactor.RedactText(report.Query) : report.Query;

        writer.WriteLine(Style($"spt-il2cpp-doctor v{report.ToolVersion} :: {report.Command}", AnsiBold, ansi));
        writer.WriteLine(report.Mode == FindMode.RvaLookup
            ? $"Query: --rva {displayQuery}"
            : $"Query: {displayQuery}");

        if (ReportFormatter.BuildUpstreamBaselineNotice(report.UpstreamBaseline) is { } baselineNotice)
        {
            writer.WriteLine($"Upstream baseline: {Style(baselineNotice, AnsiYellow, ansi)}");
        }

        if (report.Mode == FindMode.TypeSearch)
        {
            RenderTypeSearchText(report, writer, ansi, redactor);
        }
        else
        {
            RenderRvaLookupText(report, writer, ansi, redactor);
        }
    }

    private static void RenderTypeSearchText(FindReport report, TextWriter writer, bool ansi, PathRedactor? redactor)
    {
        if (!report.Found)
        {
            writer.WriteLine();
            writer.WriteLine($"{Style("Status:", AnsiRed, ansi)} NOT FOUND (0 matching types)");
            if (!string.IsNullOrWhiteSpace(report.Notes))
            {
                writer.WriteLine($"Note: {(redactor is not null ? redactor.RedactText(report.Notes) : report.Notes)}");
            }

            return;
        }

        writer.WriteLine();
        writer.WriteLine(
            $"Summary: matches={report.TotalMatches.ToString(CultureInfo.InvariantCulture)} " +
            $"(showing {report.ReturnedMatches.ToString(CultureInfo.InvariantCulture)})");

        if (report.Types is { Count: > 0 })
        {
            writer.WriteLine();
            foreach (var t in report.Types)
            {
                var obfSuffix = !string.IsNullOrWhiteSpace(t.ObfuscatedName)
                    ? $" [ObfuscatedName(\"{t.ObfuscatedName}\")]"
                    : string.Empty;
                writer.WriteLine($"  [{t.AssemblyName}] {t.FullName} ({t.TypeKind}){obfSuffix}");
            }
        }

        if (report.OmittedByLimit > 0)
        {
            writer.WriteLine();
            writer.WriteLine(report.ReturnedMatches == 0
                ? $"Showing 0 of {report.TotalMatches.ToString(CultureInfo.InvariantCulture)} match(es) (--limit 0 summary-only; {report.OmittedByLimit.ToString(CultureInfo.InvariantCulture)} omitted)."
                : $"Showing {report.ReturnedMatches.ToString(CultureInfo.InvariantCulture)} of {report.TotalMatches.ToString(CultureInfo.InvariantCulture)} match(es) ({report.OmittedByLimit.ToString(CultureInfo.InvariantCulture)} omitted by --limit; raise --limit to show more).");
        }

        if (!string.IsNullOrWhiteSpace(report.Notes))
        {
            writer.WriteLine();
            writer.WriteLine($"Note: {(redactor is not null ? redactor.RedactText(report.Notes) : report.Notes)}");
        }
    }

    private static void RenderRvaLookupText(FindReport report, TextWriter writer, bool ansi, PathRedactor? redactor)
    {
        var rva = report.RvaLookup;
        if (rva is null || !report.Found)
        {
            writer.WriteLine();
            writer.WriteLine($"{Style("Status:", AnsiRed, ansi)} NOT FOUND");
            if (!string.IsNullOrWhiteSpace(report.Notes))
            {
                writer.WriteLine($"Note: {(redactor is not null ? redactor.RedactText(report.Notes) : report.Notes)}");
            }

            return;
        }

        writer.WriteLine();
        var matchColor = rva.MatchKind switch
        {
            RvaMatchKind.Exact or RvaMatchKind.PdataFunctionStart => AnsiGreen,
            RvaMatchKind.ApproximateFloor => AnsiYellow,
            _ => AnsiCyan,
        };
        var kindLabel = Style($"[{rva.MatchKind}]", matchColor, ansi);

        if (rva.MatchKind == RvaMatchKind.NativeSubroutine)
        {
            var offsetSuffix = rva.OffsetFromStart is > 0
                ? string.Create(CultureInfo.InvariantCulture, $"+0x{rva.OffsetFromStart.Value:X}")
                : string.Empty;
            var isChainedChunk = !string.IsNullOrEmpty(rva.ResolvedRva) &&
                !string.Equals(rva.ResolvedRva, rva.PdataBegin, StringComparison.OrdinalIgnoreCase);
            var rangeLabel = isChainedChunk ? "chained .pdata chunk" : ".pdata range";
            writer.WriteLine($"Match: {kindLabel} {rva.NativeSubroutine}{offsetSuffix} ({rangeLabel} [{rva.PdataBegin}, {rva.PdataEnd}))");
        }
        else
        {
            var offsetPart = rva.OffsetFromStart is > 0
                ? string.Create(CultureInfo.InvariantCulture, $" (start={rva.ResolvedRva}, offset=+0x{rva.OffsetFromStart.Value:X})")
                : rva.MatchKind == RvaMatchKind.PdataFunctionStart && !string.IsNullOrEmpty(rva.ResolvedRva)
                    ? $" (start={rva.ResolvedRva}, chained)"
                    : string.Empty;
            var pdataPart = rva.HasPdataUnwindEntry.HasValue
                ? rva.HasPdataUnwindEntry.Value
                    ? $", pdata=[{rva.PdataBegin}, {rva.PdataEnd})"
                    : ", pdata=absent (leaf)"
                : string.Empty;
            writer.WriteLine(
                $"Match: {kindLabel} {rva.QueriedRva}{offsetPart}{pdataPart} | " +
                $"methods={report.TotalMatches.ToString(CultureInfo.InvariantCulture)} " +
                $"(showing {report.ReturnedMatches.ToString(CultureInfo.InvariantCulture)})");
        }

        if (rva.Methods.Count > 0)
        {
            writer.WriteLine();
            foreach (var m in rva.Methods)
            {
                var leafTag = m.IsPdataLeaf ? " [pdata-leaf]" : string.Empty;
                writer.WriteLine($"  [{m.AssemblyName}] {m.DeclaringType} :: {m.Signature} (token={m.MetadataToken}, rva={m.Rva}){leafTag}");
            }
        }

        if (report.OmittedByLimit > 0)
        {
            writer.WriteLine();
            writer.WriteLine(report.ReturnedMatches == 0
                ? $"Showing 0 of {report.TotalMatches.ToString(CultureInfo.InvariantCulture)} method(s) (--limit 0 summary-only; {report.OmittedByLimit.ToString(CultureInfo.InvariantCulture)} omitted)."
                : $"Showing {report.ReturnedMatches.ToString(CultureInfo.InvariantCulture)} of {report.TotalMatches.ToString(CultureInfo.InvariantCulture)} method(s) ({report.OmittedByLimit.ToString(CultureInfo.InvariantCulture)} omitted by --limit; raise --limit to show more).");
        }

        if (!string.IsNullOrWhiteSpace(report.Notes))
        {
            writer.WriteLine();
            writer.WriteLine($"Note: {(redactor is not null ? redactor.RedactText(report.Notes) : report.Notes)}");
        }
    }

    public static void RenderJson(FindReport report, TextWriter writer, PathRedactor? redactor = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteNumber("schemaVersion", report.SchemaVersion);
            json.WriteString("toolVersion", report.ToolVersion);
            json.WriteString("command", report.Command);
            json.WriteString("mode", report.Mode.ToString());
            json.WriteString("query", redactor is not null ? redactor.RedactText(report.Query) : report.Query);
            json.WriteBoolean("found", report.Found);

            json.WriteStartObject("capabilities");
            json.WriteBoolean("interopAssembliesLoaded", report.Capabilities.InteropAssembliesLoaded);
            json.WriteBoolean("referenceStubsOnly", report.Capabilities.ReferenceStubsOnly);
            json.WriteBoolean("methodAddressDbLoaded", report.Capabilities.MethodAddressDbLoaded);
            json.WriteBoolean("pdataLoaded", report.Capabilities.PdataLoaded);
            json.WriteEndObject();

            json.WriteStartObject("summary");
            json.WriteNumber("totalMatches", report.TotalMatches);
            json.WriteNumber("returnedMatches", report.ReturnedMatches);
            json.WriteNumber("omittedByLimit", report.OmittedByLimit);
            json.WriteEndObject();

            if (report.Types is { } types)
            {
                json.WriteStartArray("types");
                foreach (var t in types)
                {
                    json.WriteStartObject();
                    json.WriteString("assemblyName", t.AssemblyName);
                    json.WriteString("fullName", t.FullName);
                    json.WriteString("obfuscatedName", t.ObfuscatedName);
                    json.WriteString("typeKind", t.TypeKind);
                    json.WriteString("matchedOn", t.MatchedOn);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
            }

            if (report.RvaLookup is { } rva)
            {
                json.WriteStartObject("rvaLookup");
                json.WriteString("queriedRva", rva.QueriedRva);
                json.WriteString("matchKind", rva.MatchKind.ToString());
                json.WriteString("resolvedRva", rva.ResolvedRva);
                if (rva.OffsetFromStart.HasValue)
                {
                    json.WriteNumber("offsetFromStart", rva.OffsetFromStart.Value);
                }
                else
                {
                    json.WriteNull("offsetFromStart");
                }
                json.WriteString("pdataBegin", rva.PdataBegin);
                json.WriteString("pdataEnd", rva.PdataEnd);
                if (rva.HasPdataUnwindEntry.HasValue)
                {
                    json.WriteBoolean("hasPdataUnwindEntry", rva.HasPdataUnwindEntry.Value);
                }
                else
                {
                    json.WriteNull("hasPdataUnwindEntry");
                }
                json.WriteBoolean("isPdataLeaf", rva.IsPdataLeaf);
                json.WriteString("nativeSubroutine", rva.NativeSubroutine);
                json.WriteNumber("sharedRvaCount", rva.SharedRvaCount);

                json.WriteStartArray("methods");
                foreach (var m in rva.Methods)
                {
                    json.WriteStartObject();
                    json.WriteString("assemblyName", m.AssemblyName);
                    json.WriteString("declaringType", m.DeclaringType);
                    json.WriteString("methodName", m.MethodName);
                    json.WriteString("signature", m.Signature);
                    json.WriteString("metadataToken", m.MetadataToken);
                    json.WriteString("rva", m.Rva);
                    json.WriteBoolean("isPdataLeaf", m.IsPdataLeaf);
                    json.WriteEndObject();
                }
                json.WriteEndArray();

                json.WriteEndObject();
            }

            json.WriteString("notes", redactor is not null ? redactor.RedactText(report.Notes) : report.Notes);
            json.WriteEndObject();
        }

        writer.WriteLine(Encoding.UTF8.GetString(buffer.ToArray()));
    }

    private static string Style(string text, string ansiCode, bool enabled) =>
        enabled ? $"{ansiCode}{text}{AnsiReset}" : text;
}
