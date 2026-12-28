using System.Globalization;
using System.Text;
using System.Text.Json;
using SptIl2CppDoctor.Core.Models;

namespace SptIl2CppDoctor.Core.Formatting;

public static class InspectReportRenderer
{
    private const string AnsiReset = "\u001b[0m";
    private const string AnsiBold = "\u001b[1m";
    private const string AnsiRed = "\u001b[31m";
    private const string AnsiGreen = "\u001b[32m";
    private const string AnsiYellow = "\u001b[33m";
    private const string AnsiCyan = "\u001b[36m";

    public static void RenderText(
        InspectReport report,
        TextWriter writer,
        bool? useAnsi = null,
        PathRedactor? redactor = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        var ansi = useAnsi ?? TextReportRenderer.ShouldUseAnsiColor(writer);

        writer.WriteLine(Style($"spt-il2cpp-doctor v{report.ToolVersion} :: {report.Command}", AnsiBold, ansi));
        var displayQuery = redactor is not null ? redactor.RedactText(report.Query) : report.Query;
        writer.WriteLine($"Query: {displayQuery}");
        var (checkScope, isDegradedScope) = ReportFormatter.BuildCheckScopeSummary(report);
        writer.WriteLine($"Check scope: {Style(checkScope, AnsiYellow, ansi && isDegradedScope)}");
        if (ReportFormatter.BuildUpstreamBaselineNotice(report.UpstreamBaseline) is { } baselineNotice)
        {
            writer.WriteLine($"Upstream baseline: {Style(baselineNotice, AnsiYellow, ansi)}");
        }

        if (report.Type is { } t)
        {
            writer.WriteLine();
            var obfSuffix = !string.IsNullOrWhiteSpace(t.ObfuscatedName) ? $" [ObfuscatedName(\"{t.ObfuscatedName}\")]" : string.Empty;
            writer.WriteLine($"Type: [{t.AssemblyName}] {t.FullName} ({t.TypeKind}, tier={t.OriginTier}, token={t.MetadataToken}){obfSuffix}");
            if (t.BaseChain.Count > 0)
            {
                writer.WriteLine($"  Base chain: {string.Join(" -> ", t.BaseChain)}");
            }

            if (t.Interfaces.Count > 0)
            {
                writer.WriteLine($"  Interfaces: {string.Join(", ", t.Interfaces)}");
            }

            var wrapperKind = t.IsNonBlittableValueTypeBox
                ? $"Non-blittable Il2CppSystem.ValueType heap-box wrapper (hasClone={FormatBool(t.HasCloneMethod)})"
                : t.IsBlittableClrValueType
                    ? "Blittable CLR value type (System.ValueType)"
                    : t.IsIl2CppObjectBase
                        ? "Il2CppObjectBase reference wrapper"
                        : "Managed CLR type";
            writer.WriteLine($"  IL2CPP status: {wrapperKind}");
            writer.WriteLine(
                $"  Members: methods={t.MethodCount.ToString(CultureInfo.InvariantCulture)}, " +
                $"properties={t.PropertyCount.ToString(CultureInfo.InvariantCulture)}, " +
                $"fields={t.FieldCount.ToString(CultureInfo.InvariantCulture)}");

            if (report.Properties is { } props)
            {
                writer.WriteLine();
                if (props.Count == 0)
                {
                    writer.WriteLine("Properties (0): (none)");
                }
                else
                {
                    writer.WriteLine($"Properties ({props.Count.ToString(CultureInfo.InvariantCulture)}):");
                    foreach (var p in props)
                    {
                        var staticPrefix = p.IsStatic ? "static " : string.Empty;
                        var accessors = (p.HasGetter, p.HasSetter) switch
                        {
                            (true, true) => "get; set;",
                            (true, false) => "get;",
                            (false, true) => "set;",
                            _ => string.Empty,
                        };
                        writer.WriteLine($"  {staticPrefix}{p.Type} {p.Name} {{ {accessors} }} [{p.BackingKind}]");
                    }
                }
            }

            if (report.Fields is { } fields)
            {
                writer.WriteLine();
                if (fields.Count == 0)
                {
                    writer.WriteLine("Fields (0): (none)");
                }
                else
                {
                    writer.WriteLine($"Fields ({fields.Count.ToString(CultureInfo.InvariantCulture)}):");
                    foreach (var f in fields)
                    {
                        var modifiers = FormatFieldModifiers(f);
                        writer.WriteLine($"  {modifiers}{f.Type} {f.Name}");
                    }
                }
            }

            if (report.NestedTypes is { } nestedTypes)
            {
                writer.WriteLine();
                if (nestedTypes.Count == 0)
                {
                    writer.WriteLine("Nested Types (0): (none)");
                }
                else
                {
                    writer.WriteLine($"Nested Types ({nestedTypes.Count.ToString(CultureInfo.InvariantCulture)}):");
                    foreach (var nt in nestedTypes)
                    {
                        var vis = nt.IsPublic ? "public" : "non-public";
                        var nestedObf = !string.IsNullOrWhiteSpace(nt.ObfuscatedName)
                            ? $" [ObfuscatedName(\"{nt.ObfuscatedName}\")]"
                            : string.Empty;
                        writer.WriteLine(
                            $"  {nt.FullName} ({nt.TypeKind}, {vis}, methods={nt.MethodCount.ToString(CultureInfo.InvariantCulture)}){nestedObf}");
                    }
                }
            }
        }

        if (!report.Found)
        {
            writer.WriteLine();
            writer.WriteLine($"{Style("Status:", AnsiRed, ansi)} NOT FOUND ({report.TargetKind})");
            if (!string.IsNullOrWhiteSpace(report.Notes))
            {
                var displayNotes = redactor is not null ? redactor.RedactText(report.Notes) : report.Notes;
                writer.WriteLine($"Note: {displayNotes}");
            }

            if (BuildActionableNextFooter(report, isDegradedScope) is { } notFoundNext)
            {
                writer.WriteLine($"{Style("Next:", AnsiCyan, ansi)} {notFoundNext}");
            }

            return;
        }

        writer.WriteLine();
        var summaryBuckets = new List<string>(7)
        {
            $"Patchable={report.PatchableCount.ToString(CultureInfo.InvariantCulture)}",
            $"Inlined={report.InlinedCount.ToString(CultureInfo.InvariantCulture)}",
            report.SharedNativeBodyCount != report.ExclusiveSharedRvaCount
                ? $"SharedRva={report.ExclusiveSharedRvaCount.ToString(CultureInfo.InvariantCulture)} ({report.SharedNativeBodyCount.ToString(CultureInfo.InvariantCulture)} total)"
                : $"SharedRva={report.ExclusiveSharedRvaCount.ToString(CultureInfo.InvariantCulture)}",
            report.GenericSharedBodyCount != report.ExclusiveGenericSharedCount
                ? $"GenericShared={report.ExclusiveGenericSharedCount.ToString(CultureInfo.InvariantCulture)} ({report.GenericSharedBodyCount.ToString(CultureInfo.InvariantCulture)} total)"
                : $"GenericShared={report.ExclusiveGenericSharedCount.ToString(CultureInfo.InvariantCulture)}",
            $"Unpatchable={report.UnpatchableCount.ToString(CultureInfo.InvariantCulture)}",
        };
        if (report.ManagedWrapperCount > 0)
        {
            summaryBuckets.Add($"Managed={report.ManagedWrapperCount.ToString(CultureInfo.InvariantCulture)}");
        }

        if (report.ReferenceStubUnknownCount > 0)
        {
            summaryBuckets.Add($"RefStub={report.ReferenceStubUnknownCount.ToString(CultureInfo.InvariantCulture)}");
        }

        writer.WriteLine(
            $"Summary: methods={report.TotalMethods.ToString(CultureInfo.InvariantCulture)} | " +
            $"{string.Join(", ", summaryBuckets)} | " +
            $"1-hop callers={report.OneHopCallerCount.ToString(CultureInfo.InvariantCulture)} " +
            $"(ambiguous={report.AmbiguousCallerCount.ToString(CultureInfo.InvariantCulture)})");

        var omissionHint = BuildOmissionHint(report);
        if (report.Methods.Count == 0)
        {
            if (omissionHint is not null)
            {
                writer.WriteLine(omissionHint);
            }

            if (!string.IsNullOrWhiteSpace(report.Notes))
            {
                var displayEmptyNotes = redactor is not null ? redactor.RedactText(report.Notes) : report.Notes;
                writer.WriteLine($"Note: {displayEmptyNotes}");
            }

            if (BuildActionableNextFooter(report, isDegradedScope) is { } emptyNext)
            {
                writer.WriteLine();
                writer.WriteLine($"{Style("Next:", AnsiCyan, ansi)} {emptyNext}");
            }

            return;
        }

        writer.WriteLine();
        for (var methodIndex = 0; methodIndex < report.Methods.Count; methodIndex++)
        {
            if (methodIndex > 0)
            {
                writer.WriteLine();
            }

            var m = report.Methods[methodIndex];
            var obfTag = !string.IsNullOrWhiteSpace(m.ObfuscatedName) ? $" [ObfuscatedName(\"{m.ObfuscatedName}\")]" : string.Empty;
            var prioTag = m.OverloadResolutionPriority is { } prio and not 0
                ? string.Create(CultureInfo.InvariantCulture, $" [OverloadResolutionPriority({prio})]")
                : m.HasNegativeOverloadPriority
                    ? " [OverloadResolutionPriority(-1)]"
                    : string.Empty;
            var verdictTag = Style($"[{m.Verdict}]", GetVerdictAnsiColor(m.Verdict), ansi);
            writer.WriteLine($"{verdictTag} {m.Signature} (token={m.MetadataToken}, backing={m.BackingKind}){obfTag}{prioTag}");

            var nativeParts = new List<string>(5);
            if (m.NativeBody.Rva is not null)
            {
                nativeParts.Add($"rva={m.NativeBody.Rva}");
            }
            else if (m.BackingKind is Metadata.Il2CppBackingKind.NativeMethod or Metadata.Il2CppBackingKind.NativeInterfaceMethod)
            {
                nativeParts.Add("rva=<unmapped>");
            }

            if (m.NativeBody.SharedRvaCount > 1)
            {
                nativeParts.Add($"sharedCount={m.NativeBody.SharedRvaCount.ToString(CultureInfo.InvariantCulture)}");
            }

            if (m.NativeBody.SharedBodyGuard is not (SharedBodyGuardStatus.NotApplicable or SharedBodyGuardStatus.NotShared))
            {
                nativeParts.Add($"sharedBodyGuard={m.NativeBody.SharedBodyGuard}");
            }

            if (m.NativeBody.HasPdataUnwindEntry.HasValue)
            {
                var pdataLabel = m.NativeBody.HasPdataUnwindEntry.Value
                    ? "present"
                    : m.NativeBody.IsPdataInlinedLeaf
                        ? "absent (inlined leaf!)"
                        : "absent";
                nativeParts.Add($"pdata={pdataLabel}");
            }

            if (m.CallerCount.HasValue)
            {
                nativeParts.Add($"callerCount={m.CallerCount.Value.ToString(CultureInfo.InvariantCulture)}");
            }

            if (nativeParts.Count > 0)
            {
                writer.WriteLine($"  Native: {string.Join(", ", nativeParts)}");
            }

            if (m.NativeBody.Sharers.Count > 0)
            {
                writer.WriteLine($"  Sharers: {string.Join(", ", m.NativeBody.Sharers)}");
            }

            if (m.InlinedInto is { } inlined)
            {
                var fwdPart = !string.IsNullOrWhiteSpace(inlined.ForwardsTo)
                    ? $", forwardsTo={inlined.ForwardsTo}"
                    : string.Empty;
                writer.WriteLine(
                    $"  InlinedInto: count={inlined.Count.ToString(CultureInfo.InvariantCulture)}, " +
                    $"directCalls={inlined.DirectCalls.ToString(CultureInfo.InvariantCulture)}{fwdPart}");
            }

            foreach (var note in m.PatchNotes)
            {
                writer.WriteLine($"  Note: {note}");
            }

            if (m.OneHopCallers.Count > 0)
            {
                writer.WriteLine("  1-Hop Callers & Forwarders:");
                RenderCallerResolutions(m.OneHopCallers, indentLevel: 0, writer, ansi);
            }
        }

        if (omissionHint is not null)
        {
            writer.WriteLine();
            writer.WriteLine(omissionHint);
        }

        if (!string.IsNullOrWhiteSpace(report.Notes))
        {
            writer.WriteLine();
            var displayNotes = redactor is not null ? redactor.RedactText(report.Notes) : report.Notes;
            writer.WriteLine($"Note: {displayNotes}");
        }

        if (BuildActionableNextFooter(report, isDegradedScope) is { } actionableNext)
        {
            writer.WriteLine();
            writer.WriteLine($"{Style("Next:", AnsiCyan, ansi)} {actionableNext}");
        }
    }

    private static string? BuildActionableNextFooter(InspectReport report, bool isDegradedScope)
    {
        if (!report.Found)
        {
            if (!report.Capabilities.InteropAssembliesLoaded)
            {
                return "Point --spt-dir (or $env:SPT_DIR) at a launched SPT 5.0 install directory and re-run.";
            }

            if (report.Notes.Contains("SPTIL035", StringComparison.Ordinal))
            {
                return "Inspect the declaring base type noted above and target it in Harmony.";
            }

            if (report.Notes.Contains("Did you mean:", StringComparison.Ordinal))
            {
                return "Re-run 'spt-il2cpp-doctor inspect' with one of the suggested symbol names above.";
            }

            return "Run 'spt-il2cpp-doctor find <keyword> --spt-dir <SPT root>' to search available SPT 5.0 types.";
        }

        if (report.Methods.Any(static m => m.IsInlined))
        {
            return "Inspect one of the 1-hop callers above (or pass --caller-depth 2) to find a safe non-inlined detour target.";
        }

        if (isDegradedScope)
        {
            return "Re-run with a full launched SPT 5.0 --spt-dir (or $env:SPT_DIR) to verify MethodAddressToToken.db and GameAssembly.dll .pdata.";
        }

        return null;
    }

    private static void RenderCallerResolutions(
        IReadOnlyList<InspectedCallerResolution> callers,
        int indentLevel,
        TextWriter writer,
        bool ansi)
    {
        var itemIndent = new string(' ', 4 + (indentLevel * 4));
        var detailIndent = new string(' ', 6 + (indentLevel * 4));

        foreach (var hop in callers)
        {
            var engineTag = hop.IsGlobalEngineOrBcl ? " [GlobalEngine/BCL]" : string.Empty;
            var ambigTag = hop.AmbiguousOverload ? $" {Style("[AMBIGUOUS OVERLOAD]", AnsiYellow, ansi)}" : string.Empty;

            if (hop.Status == CallerResolutionStatus.Resolved && hop.Candidates.Count == 1)
            {
                var c = hop.Candidates[0];
                var rvaPart = c.NativeRva is not null ? $", rva={c.NativeRva}" : string.Empty;
                var candVerdict = Style($"[{c.Verdict}]", GetVerdictAnsiColor(c.Verdict), ansi);
                writer.WriteLine(
                    $"{itemIndent}- ({hop.Relation}) {hop.RawDescription} -> {candVerdict} [{c.AssemblyName}]{c.DeclaringType}.{c.MethodName} " +
                    $"(token={c.MetadataToken}{rvaPart}){engineTag}");
                if (!string.IsNullOrWhiteSpace(hop.Notes))
                {
                    writer.WriteLine($"{detailIndent}{hop.Notes}");
                }

                if (c.Callers is { Count: > 0 })
                {
                    RenderCallerResolutions(c.Callers, indentLevel + 1, writer, ansi);
                }
            }
            else if (hop.Status == CallerResolutionStatus.AmbiguousOverload)
            {
                writer.WriteLine($"{itemIndent}- ({hop.Relation}) {hop.RawDescription}{ambigTag}{engineTag}");
                foreach (var c in hop.Candidates)
                {
                    var candVerdict = Style($"[{c.Verdict}]", GetVerdictAnsiColor(c.Verdict), ansi);
                    writer.WriteLine(
                        $"{detailIndent}* {candVerdict} [{c.AssemblyName}]{c.DeclaringType} :: {c.Signature} (token={c.MetadataToken})");
                }
            }
            else
            {
                var subRva = hop.NativeRva is not null ? $" (rva={hop.NativeRva})" : string.Empty;
                writer.WriteLine($"{itemIndent}- ({hop.Relation}) {hop.RawDescription} -> [{hop.Status}]{subRva}{engineTag}");
                if (!string.IsNullOrWhiteSpace(hop.Notes))
                {
                    writer.WriteLine($"{detailIndent}{hop.Notes}");
                }
            }
        }
    }

    private static string? BuildOmissionHint(InspectReport report)
    {
        var omittedFields = report.OmittedFieldAccessors;
        var omittedFilter = report.OmittedByFilter;
        var omittedLimit = report.OmittedByLimit;
        if (omittedFields <= 0 && omittedFilter <= 0 && omittedLimit <= 0)
        {
            return null;
        }

        var returned = report.ReturnedMethods.ToString(CultureInfo.InvariantCulture);
        var total = report.TotalMethods.ToString(CultureInfo.InvariantCulture);

        if (omittedFields == 0 && omittedFilter == 0 && report.ReturnedMethods == 0 && omittedLimit > 0)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"Showing 0 of {total} method(s) (--limit 0 summary-only; {omittedLimit} omitted).");
        }

        var reasons = new List<string>(3);
        var tips = new List<string>(3);

        if (omittedFields > 0)
        {
            reasons.Add(string.Create(CultureInfo.InvariantCulture, $"{omittedFields} unpatchable field accessor(s) hidden by default"));
            tips.Add("pass --include-field-accessors");
        }

        if (omittedFilter > 0)
        {
            reasons.Add(string.Create(CultureInfo.InvariantCulture, $"{omittedFilter} omitted by --filter/--patchable-only"));
            tips.Add("broaden/omit --filter or --patchable-only");
        }

        if (omittedLimit > 0)
        {
            reasons.Add(report.ReturnedMethods == 0
                ? string.Create(CultureInfo.InvariantCulture, $"{omittedLimit} omitted by --limit 0")
                : string.Create(CultureInfo.InvariantCulture, $"{omittedLimit} omitted by --limit"));
            tips.Add("raise/omit --limit");
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"Showing {returned} of {total} method(s) ({string.Join(", ", reasons)}; {string.Join(" or ", tips)} to show more).");
    }

    public static void RenderJson(InspectReport report, TextWriter writer, PathRedactor? redactor = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine(RenderJsonToString(report, redactor));
    }

    private static string RenderJsonToString(InspectReport report, PathRedactor? redactor)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteNumber("schemaVersion", report.SchemaVersion);
            json.WriteString("toolVersion", report.ToolVersion);
            json.WriteString("command", report.Command);
            json.WriteString("query", redactor is not null ? redactor.RedactText(report.Query) : report.Query);
            json.WriteBoolean("found", report.Found);
            json.WriteString("targetKind", report.TargetKind.ToString());

            json.WriteStartObject("capabilities");
            json.WriteBoolean("interopAssembliesLoaded", report.Capabilities.InteropAssembliesLoaded);
            json.WriteBoolean("referenceStubsOnly", report.Capabilities.ReferenceStubsOnly);
            json.WriteBoolean("methodAddressDbLoaded", report.Capabilities.MethodAddressDbLoaded);
            json.WriteBoolean("pdataLoaded", report.Capabilities.PdataLoaded);
            json.WriteEndObject();

            json.WriteStartObject("summary");
            json.WriteNumber("totalMethods", report.TotalMethods);
            json.WriteNumber("returnedMethods", report.ReturnedMethods);
            json.WriteNumber("omittedFieldAccessors", report.OmittedFieldAccessors);
            if (report.OmittedByFilter > 0)
            {
                json.WriteNumber("omittedByFilter", report.OmittedByFilter);
            }
            json.WriteNumber("omittedByLimit", report.OmittedByLimit);
            json.WriteNumber("patchableCount", report.PatchableCount);
            json.WriteNumber("inlinedCount", report.InlinedCount);
            json.WriteNumber("sharedNativeBodyCount", report.SharedNativeBodyCount);
            json.WriteNumber("genericSharedBodyCount", report.GenericSharedBodyCount);
            json.WriteNumber("unpatchableCount", report.UnpatchableCount);
            json.WriteNumber("oneHopCallerCount", report.OneHopCallerCount);
            json.WriteNumber("ambiguousCallerCount", report.AmbiguousCallerCount);
            json.WriteEndObject();

            if (report.Type is { } t)
            {
                json.WritePropertyName("type");
                WriteTypeJson(json, t, redactor);
            }
            else
            {
                json.WriteNull("type");
            }

            json.WriteStartArray("methods");
            foreach (var m in report.Methods)
            {
                WriteMethodJson(json, m);
            }
            json.WriteEndArray();

            if (report.Properties is { } props)
            {
                json.WriteStartArray("properties");
                foreach (var p in props)
                {
                    WritePropertyJson(json, p);
                }
                json.WriteEndArray();
            }

            if (report.Fields is { } fields)
            {
                json.WriteStartArray("fields");
                foreach (var f in fields)
                {
                    WriteFieldJson(json, f);
                }
                json.WriteEndArray();
            }

            if (report.NestedTypes is { } nestedTypes)
            {
                json.WriteStartArray("nestedTypes");
                foreach (var nt in nestedTypes)
                {
                    WriteNestedTypeJson(json, nt);
                }
                json.WriteEndArray();
            }

            json.WriteString("notes", redactor is not null ? redactor.RedactText(report.Notes) : report.Notes);
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static string FormatFieldModifiers(InspectedFieldInfo field)
    {
        var parts = new List<string>(4);
        if (field.IsPublic)
        {
            parts.Add("public");
        }

        if (field.IsLiteral)
        {
            parts.Add("const");
        }
        else
        {
            if (field.IsStatic)
            {
                parts.Add("static");
            }

            if (field.IsInitOnly)
            {
                parts.Add("readonly");
            }
        }

        return parts.Count > 0 ? $"{string.Join(' ', parts)} " : string.Empty;
    }

    private static void WritePropertyJson(Utf8JsonWriter json, InspectedPropertyInfo p)
    {
        json.WriteStartObject();
        json.WriteString("name", p.Name);
        json.WriteString("type", p.Type);
        json.WriteBoolean("hasGetter", p.HasGetter);
        json.WriteBoolean("hasSetter", p.HasSetter);
        json.WriteBoolean("isStatic", p.IsStatic);
        json.WriteString("backingKind", p.BackingKind.ToString());
        json.WriteEndObject();
    }

    private static void WriteFieldJson(Utf8JsonWriter json, InspectedFieldInfo f)
    {
        json.WriteStartObject();
        json.WriteString("name", f.Name);
        json.WriteString("type", f.Type);
        json.WriteBoolean("isStatic", f.IsStatic);
        json.WriteBoolean("isLiteral", f.IsLiteral);
        json.WriteBoolean("isInitOnly", f.IsInitOnly);
        json.WriteBoolean("isPublic", f.IsPublic);
        json.WriteEndObject();
    }

    private static void WriteNestedTypeJson(Utf8JsonWriter json, InspectedNestedTypeInfo nt)
    {
        json.WriteStartObject();
        json.WriteString("fullName", nt.FullName);
        json.WriteString("name", nt.Name);
        json.WriteString("typeKind", nt.TypeKind);
        json.WriteBoolean("isPublic", nt.IsPublic);
        json.WriteString("obfuscatedName", nt.ObfuscatedName);
        json.WriteNumber("methodCount", nt.MethodCount);
        json.WriteEndObject();
    }

    private static void WriteTypeJson(Utf8JsonWriter json, InspectedTypeInfo t, PathRedactor? redactor)
    {
        json.WriteStartObject();
        json.WriteString("assemblyName", t.AssemblyName);
        json.WriteString("assemblyPath", redactor is not null ? redactor.RedactPath(t.AssemblyPath, preserveDllSuffix: true) : t.AssemblyPath);
        json.WriteString("originTier", t.OriginTier.ToString());
        json.WriteBoolean("isReferenceAssembly", t.IsReferenceAssembly);
        json.WriteString("fullName", t.FullName);
        json.WriteString("metadataToken", t.MetadataToken);
        json.WriteString("typeKind", t.TypeKind);
        json.WriteBoolean("isAbstract", t.IsAbstract);
        json.WriteBoolean("isSealed", t.IsSealed);
        json.WriteNumber("genericArity", t.GenericArity);
        json.WriteString("obfuscatedName", t.ObfuscatedName);

        json.WriteStartArray("baseChain");
        foreach (var b in t.BaseChain)
        {
            json.WriteStringValue(b);
        }
        json.WriteEndArray();

        json.WriteStartArray("interfaces");
        foreach (var iface in t.Interfaces)
        {
            json.WriteStringValue(iface);
        }
        json.WriteEndArray();

        json.WriteBoolean("isIl2CppObjectBase", t.IsIl2CppObjectBase);
        json.WriteBoolean("isNonBlittableValueTypeBox", t.IsNonBlittableValueTypeBox);
        json.WriteBoolean("isBlittableClrValueType", t.IsBlittableClrValueType);
        json.WriteBoolean("hasCloneMethod", t.HasCloneMethod);
        json.WriteNumber("fieldCount", t.FieldCount);
        json.WriteNumber("propertyCount", t.PropertyCount);
        json.WriteNumber("methodCount", t.MethodCount);
        json.WriteEndObject();
    }

    private static void WriteMethodJson(Utf8JsonWriter json, InspectedMethodInfo m)
    {
        json.WriteStartObject();
        json.WriteString("name", m.Name);
        json.WriteString("signature", m.Signature);
        json.WriteString("metadataToken", m.MetadataToken);
        json.WriteString("obfuscatedName", m.ObfuscatedName);
        json.WriteBoolean("isStatic", m.IsStatic);
        json.WriteBoolean("isVirtual", m.IsVirtual);
        json.WriteBoolean("isAbstract", m.IsAbstract);
        json.WriteBoolean("isConstructor", m.IsConstructor);
        json.WriteNumber("genericArity", m.GenericArity);
        json.WriteString("backingKind", m.BackingKind.ToString());
        json.WriteBoolean("hasNegativeOverloadPriority", m.HasNegativeOverloadPriority);

        if (m.CallerCount.HasValue)
        {
            json.WriteNumber("callerCount", m.CallerCount.Value);
        }
        else
        {
            json.WriteNull("callerCount");
        }

        if (m.InlinedInto is { } inlined)
        {
            json.WriteStartObject("inlinedInto");
            json.WriteNumber("count", inlined.Count);
            json.WriteNumber("directCalls", inlined.DirectCalls);
            json.WriteStartArray("callers");
            foreach (var c in inlined.Callers)
            {
                json.WriteStringValue(c);
            }
            json.WriteEndArray();
            json.WriteString("forwardsTo", inlined.ForwardsTo);
            json.WriteEndObject();
        }
        else
        {
            json.WriteNull("inlinedInto");
        }

        json.WriteStartObject("nativeBody");
        json.WriteString("rva", m.NativeBody.Rva);
        json.WriteNumber("sharedRvaCount", m.NativeBody.SharedRvaCount);
        json.WriteStartArray("sharers");
        foreach (var s in m.NativeBody.Sharers)
        {
            json.WriteStringValue(s);
        }
        json.WriteEndArray();
        json.WriteString("sharedBodyGuard", m.NativeBody.SharedBodyGuard.ToString());
        if (m.NativeBody.HasPdataUnwindEntry.HasValue)
        {
            json.WriteBoolean("hasPdataUnwindEntry", m.NativeBody.HasPdataUnwindEntry.Value);
        }
        else
        {
            json.WriteNull("hasPdataUnwindEntry");
        }
        json.WriteBoolean("isPdataInlinedLeaf", m.NativeBody.IsPdataInlinedLeaf);
        json.WriteEndObject();

        json.WriteBoolean("isInlined", m.IsInlined);
        json.WriteBoolean("isSharedNativeBody", m.IsSharedNativeBody);
        json.WriteBoolean("isGenericSharedBody", m.IsGenericSharedBody);
        json.WriteString("verdict", m.Verdict.ToString());

        json.WriteStartArray("patchNotes");
        foreach (var note in m.PatchNotes)
        {
            json.WriteStringValue(note);
        }
        json.WriteEndArray();

        json.WriteStartArray("oneHopCallers");
        foreach (var hop in m.OneHopCallers)
        {
            WriteCallerResolutionJson(json, hop);
        }
        json.WriteEndArray();

        json.WriteEndObject();
    }

    private static void WriteCallerResolutionJson(Utf8JsonWriter json, InspectedCallerResolution hop)
    {
        json.WriteStartObject();
        json.WriteString("rawDescription", hop.RawDescription);
        json.WriteString("relation", hop.Relation.ToString());
        json.WriteString("status", hop.Status.ToString());
        json.WriteBoolean("ambiguousOverload", hop.AmbiguousOverload);
        json.WriteBoolean("isGlobalEngineOrBcl", hop.IsGlobalEngineOrBcl);
        json.WriteString("nativeRva", hop.NativeRva);

        json.WriteStartArray("candidates");
        foreach (var cand in hop.Candidates)
        {
            WriteCallerCandidateJson(json, cand);
        }
        json.WriteEndArray();

        json.WriteString("notes", hop.Notes);
        json.WriteEndObject();
    }

    private static void WriteCallerCandidateJson(Utf8JsonWriter json, InspectedCallerCandidate cand)
    {
        json.WriteStartObject();
        json.WriteString("assemblyName", cand.AssemblyName);
        json.WriteString("declaringType", cand.DeclaringType);
        json.WriteString("methodName", cand.MethodName);
        json.WriteString("signature", cand.Signature);
        json.WriteString("metadataToken", cand.MetadataToken);
        json.WriteString("backingKind", cand.BackingKind.ToString());
        json.WriteString("nativeRva", cand.NativeRva);
        json.WriteNumber("sharedRvaCount", cand.SharedRvaCount);
        json.WriteString("sharedBodyGuard", cand.SharedBodyGuard.ToString());

        if (cand.CallerCount.HasValue)
        {
            json.WriteNumber("callerCount", cand.CallerCount.Value);
        }
        else
        {
            json.WriteNull("callerCount");
        }

        json.WriteBoolean("isInlined", cand.IsInlined);
        json.WriteNumber("inlinedCallerCount", cand.InlinedCallerCount);

        if (cand.DirectCalls.HasValue)
        {
            json.WriteNumber("directCalls", cand.DirectCalls.Value);
        }
        else
        {
            json.WriteNull("directCalls");
        }

        json.WriteBoolean("isPdataInlinedLeaf", cand.IsPdataInlinedLeaf);
        json.WriteBoolean("isSharedNativeBody", cand.IsSharedNativeBody);
        json.WriteBoolean("isGenericSharedBody", cand.IsGenericSharedBody);
        json.WriteString("verdict", cand.Verdict.ToString());
        if (cand.Callers is { Count: > 0 })
        {
            json.WriteStartArray("callers");
            foreach (var nestedHop in cand.Callers)
            {
                WriteCallerResolutionJson(json, nestedHop);
            }
            json.WriteEndArray();
        }
        json.WriteEndObject();
    }

    private static string FormatBool(bool value) => value ? "true" : "false";

    private static string Style(string text, string ansiCode, bool enabled) =>
        enabled ? $"{ansiCode}{text}{AnsiReset}" : text;

    private static string GetVerdictAnsiColor(PatchabilityVerdict verdict) =>
        verdict switch
        {
            PatchabilityVerdict.Patchable or PatchabilityVerdict.ManagedWrapperOrUnstripped => AnsiGreen,
            PatchabilityVerdict.InlinedByCallers
                or PatchabilityVerdict.UnpatchableFieldAccessor
                or PatchabilityVerdict.UnpatchableSyntheticOverload
                or PatchabilityVerdict.UnpatchableAbstractOrNoBody => AnsiRed,
            _ => AnsiYellow,
        };
}
