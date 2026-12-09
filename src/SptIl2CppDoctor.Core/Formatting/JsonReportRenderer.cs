using System.Text;
using System.Text.Json;
using SptIl2CppDoctor.Core.Models;

namespace SptIl2CppDoctor.Core.Formatting;

public static class JsonReportRenderer
{
    public static void Render(DoctorReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine(RenderToString(report));
    }

    private static string RenderToString(DoctorReport report)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", report.SchemaVersion);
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
            writer.WriteNumber("returnedDiagnostics", report.ReturnedDiagnostics);
            writer.WriteNumber("omittedDiagnostics", report.OmittedDiagnostics);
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
                writer.WriteString("category", d.Category);
                writer.WriteString("severity", d.Severity.ToString());
                writer.WriteString("certainty", d.Certainty.ToString());
                writer.WriteString("message", d.Message);
                writer.WriteString("recommendedFix", d.RecommendedFix);
                writer.WriteString("assemblyName", d.AssemblyName);
                writer.WriteString("assemblyPath", d.AssemblyPath);
                writer.WriteString("filePath", d.FilePath);
                WriteNullableNumber(writer, "line", d.Line);
                WriteNullableNumber(writer, "column", d.Column);
                WriteNullableNumber(writer, "endLine", d.EndLine);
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

    private static void WriteNullableNumber(Utf8JsonWriter writer, string propertyName, int? value)
    {
        if (value.HasValue)
        {
            writer.WriteNumber(propertyName, value.Value);
        }
        else
        {
            writer.WriteNull(propertyName);
        }
    }
}
