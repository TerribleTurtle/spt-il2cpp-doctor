using System.Globalization;
using SptIl2CppDoctor.Core.Models;

namespace SptIl2CppDoctor.Core.Formatting;

public sealed class PathRedactor
{
    private readonly (string ForwardPrefix, string BackslashPrefix, string Placeholder, string UriSafePlaceholder)[] _rules;
    private readonly string? _workspaceForwardPrefix;

    private PathRedactor(
        (string ForwardPrefix, string BackslashPrefix, string Placeholder, string UriSafePlaceholder)[] rules,
        string? workspaceForwardPrefix)
    {
        _rules = rules;
        _workspaceForwardPrefix = workspaceForwardPrefix;
    }

    public static PathRedactor Create(
        string? sptDir = null,
        string? spt4Dir = null,
        string? workspaceRoot = null,
        string? userProfile = null)
    {
        var resolvedUserProfile = userProfile ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string? normalizedWorkspacePrefix = null;
        if (!string.IsNullOrWhiteSpace(workspaceRoot))
        {
            var wsNorm = ReportFormatter.NormalizeSlashPath(workspaceRoot).TrimEnd('/');
            if (!string.IsNullOrEmpty(wsNorm) && wsNorm != "/" && !(wsNorm.Length == 2 && ReportFormatter.IsWindowsDrivePath(wsNorm)))
            {
                normalizedWorkspacePrefix = wsNorm;
            }
        }

        var rawEntries = new (string? Path, string Placeholder, string UriSafe)[]
        {
            (sptDir, "<SPT_DIR>", "SPT_DIR"),
            (spt4Dir, "<SPT4_DIR>", "SPT4_DIR"),
            (workspaceRoot, "<WORKSPACE>", "WORKSPACE"),
            (resolvedUserProfile, "<USER_HOME>", "USER_HOME"),
        };

        var byPrefix = new Dictionary<string, (string Forward, string Backslash, string Placeholder, string UriSafe)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (rawPath, placeholder, uriSafe) in rawEntries)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                continue;
            }

            var norm = ReportFormatter.NormalizeSlashPath(rawPath).TrimEnd('/');
            if (string.IsNullOrEmpty(norm) || norm == "/" || (norm.Length == 2 && ReportFormatter.IsWindowsDrivePath(norm)))
            {
                continue;
            }

            byPrefix.TryAdd(norm, (norm, norm.Replace('/', '\\'), placeholder, uriSafe));
        }

        var ordered = byPrefix.Values
            .OrderByDescending(static e => e.Forward.Length)
            .ThenBy(static e => e.Placeholder, StringComparer.Ordinal)
            .ToArray();

        return new PathRedactor(ordered, normalizedWorkspacePrefix);
    }

    public string RedactText(string text)
    {
        if (string.IsNullOrEmpty(text) || _rules.Length == 0)
        {
            return text;
        }

        var result = text;
        foreach (var (fwd, bwd, placeholder, _) in _rules)
        {
            result = ReplacePrefixBoundaryAware(result, fwd, placeholder);
            if (!string.Equals(bwd, fwd, StringComparison.Ordinal))
            {
                result = ReplacePrefixBoundaryAware(result, bwd, placeholder);
            }
        }

        return result;
    }

    public string RedactPath(string rawPath, bool preserveDllSuffix = false)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return rawPath;
        }

        var norm = ReportFormatter.NormalizeSlashPath(rawPath);
        foreach (var (fwd, _, placeholder, _) in _rules)
        {
            if (TryMatchPrefix(norm, fwd, out var tail))
            {
                return string.IsNullOrEmpty(tail) ? placeholder : $"{placeholder}/{tail}";
            }
        }

        if (ReportFormatter.IsRootedCrossPlatformPath(norm))
        {
            var lastSlash = norm.LastIndexOf('/');
            var leaf = lastSlash >= 0 && lastSlash + 1 < norm.Length ? norm[(lastSlash + 1)..] : string.Empty;
            if (!string.IsNullOrEmpty(leaf))
            {
                return $"<REDACTED>/{leaf}";
            }

            return preserveDllSuffix ? "<REDACTED>/assembly.dll" : "<REDACTED>";
        }

        return norm;
    }

    public bool TryGetWorkspaceRelativeUri(string rawPath, out string relativeUri)
    {
        relativeUri = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath) || string.IsNullOrEmpty(_workspaceForwardPrefix))
        {
            return false;
        }

        var norm = ReportFormatter.NormalizeSlashPath(rawPath);
        if (TryMatchPrefix(norm, _workspaceForwardPrefix, out var tail) && !string.IsNullOrEmpty(tail))
        {
            relativeUri = EscapeUriSegments(tail);
            return true;
        }

        return false;
    }

    public string RedactUriSafePath(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return string.Empty;
        }

        var norm = ReportFormatter.NormalizeSlashPath(rawPath);
        foreach (var (fwd, _, _, uriSafe) in _rules)
        {
            if (TryMatchPrefix(norm, fwd, out var tail))
            {
                var combined = string.IsNullOrEmpty(tail) ? uriSafe : $"{uriSafe}/{tail}";
                return EscapeUriSegments(combined);
            }
        }

        if (ReportFormatter.IsRootedCrossPlatformPath(norm))
        {
            var lastSlash = norm.LastIndexOf('/');
            var leaf = lastSlash >= 0 && lastSlash + 1 < norm.Length ? norm[(lastSlash + 1)..] : "file";
            return EscapeUriSegments($"REDACTED/{leaf}");
        }

        return EscapeUriSegments(norm);
    }

    private static string EscapeUriSegments(string slashPath) =>
        string.Join(
            '/',
            slashPath
                .Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Select(Uri.EscapeDataString));

    private static bool TryMatchPrefix(string normalizedPath, string normalizedPrefix, out string tail)
    {
        tail = string.Empty;
        if (!normalizedPath.StartsWith(normalizedPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (normalizedPath.Length == normalizedPrefix.Length)
        {
            return true;
        }

        if (normalizedPath[normalizedPrefix.Length] == '/')
        {
            tail = normalizedPath[(normalizedPrefix.Length + 1)..];
            return true;
        }

        return false;
    }

    private static string ReplacePrefixBoundaryAware(string input, string prefix, string replacement)
    {
        var idx = input.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
        {
            return input;
        }

        var sb = new System.Text.StringBuilder(input.Length);
        var cursor = 0;
        while (idx >= 0)
        {
            var end = idx + prefix.Length;
            if (IsValidPrefixStartBoundary(input, idx) && IsValidPrefixEndBoundary(input, end))
            {
                sb.Append(input, cursor, idx - cursor);
                sb.Append(replacement);
                cursor = end;
                idx = input.IndexOf(prefix, cursor, StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                idx = input.IndexOf(prefix, idx + 1, StringComparison.OrdinalIgnoreCase);
            }
        }

        sb.Append(input, cursor, input.Length - cursor);
        return sb.ToString();
    }

    private static bool IsValidPrefixStartBoundary(string input, int idx)
    {
        if (idx == 0)
        {
            return true;
        }

        var prev = input[idx - 1];
        if (prev is ' ' or '\t' or '\r' or '\n' or '\'' or '"' or '`' or '(' or '[' or '{' or '<' or '=' or ':' or ',' or ';')
        {
            return true;
        }

        // Allow 'file:///C:/...' and 'file:///root/...' URI prefixes while rejecting mid-path '/var/data/root/...'
        if (prev == '/')
        {
            return (idx >= 7 && input.AsSpan(idx - 7, 7).Equals("file://", StringComparison.OrdinalIgnoreCase)) ||
                   (idx >= 8 && input.AsSpan(idx - 8, 8).Equals("file:///", StringComparison.OrdinalIgnoreCase));
        }

        return false;
    }

    private static bool IsValidPrefixEndBoundary(string input, int end)
    {
        if (end >= input.Length)
        {
            return true;
        }

        var next = input[end];
        if (next is '/' or '\\' or '\'' or '"' or '`' or ')' or ']' or '}' or '>' or ',' or ';' or ':' or ' ' or '\t' or '\r' or '\n')
        {
            return true;
        }

        // Sentence-ending period ("Inspect D:\Games\SPT5.0.") is a boundary, whereas '.smith' in 'C:\Users\alice.smith' is NOT
        if (next == '.')
        {
            return end + 1 >= input.Length ||
                   char.IsWhiteSpace(input[end + 1]) ||
                   input[end + 1] is '\'' or '"' or '`' or ')' or ']' or '}' or '>' or ',' or ';';
        }

        return false;
    }
}

public static class ReportFormatter
{
    public const int DefaultApiDiffHandoffCap = 20;

    internal static readonly DiagnosticCertainty[] DisplayCertaintyOrder =
    [
        DiagnosticCertainty.ConfirmedTrap,
        DiagnosticCertainty.ApiDiffHandoff,
        DiagnosticCertainty.ManualCheck,
    ];

    public static void Format(
        DoctorReport report,
        ReportFormat format,
        TextWriter writer,
        bool full = false,
        string? baseDirectory = null,
        PathRedactor? redactor = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        if (format == ReportFormat.Sarif)
        {
            SarifReportRenderer.Render(report, writer, baseDirectory, redactor);
            return;
        }

        var effectiveReport = redactor is not null ? Redact(report, redactor) : report;

        switch (format)
        {
            case ReportFormat.Text:
                TextReportRenderer.Render(effectiveReport, writer, full, baseDirectory);
                break;
            case ReportFormat.Markdown:
                MarkdownReportRenderer.Render(effectiveReport, writer, full, baseDirectory);
                break;
            case ReportFormat.Json:
                JsonReportRenderer.Render(effectiveReport, writer);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported report format.");
        }
    }

    public static DoctorReport Redact(DoctorReport report, PathRedactor redactor)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(redactor);

        var redactedScanned = report.ScannedAssemblies
            .Select(p => redactor.RedactPath(p))
            .ToArray();

        var redactedDiags = report.Diagnostics
            .Select(d => d with
            {
                AssemblyPath = d.AssemblyPath is not null ? redactor.RedactPath(d.AssemblyPath, preserveDllSuffix: true) : null,
                FilePath = d.FilePath is not null ? redactor.RedactPath(d.FilePath) : null,
                Message = redactor.RedactText(d.Message),
                RecommendedFix = d.RecommendedFix is not null ? redactor.RedactText(d.RecommendedFix) : null,
            })
            .ToArray();

        var redactedNotices = report.FreshnessNotices
            .Select(redactor.RedactText)
            .ToArray();

        MultiAssemblySummary? redactedAssemblySummary = null;
        if (report.AssemblySummary is { } summary)
        {
            var redactedEntries = summary.BrokenEntries
                .Select(e => e with
                {
                    AssemblyName = redactor.RedactText(e.AssemblyName),
                    AssemblyPath = e.AssemblyPath is not null
                        ? redactor.RedactPath(e.AssemblyPath, preserveDllSuffix: true)
                        : null,
                })
                .ToArray();
            redactedAssemblySummary = summary with { BrokenEntries = redactedEntries };
        }

        return report.WithRedactedContent(redactedScanned, redactedDiags, redactedNotices, redactedAssemblySummary);
    }

    public static void Format(SymbolMappingReport report, ReportFormat format, TextWriter writer, PathRedactor? redactor = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        switch (format)
        {
            case ReportFormat.Text:
                SymbolReportRenderer.RenderText(report, writer, redactor: redactor);
                break;
            case ReportFormat.Json:
                SymbolReportRenderer.RenderJson(report, writer, redactor: redactor);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(format), format, "map-symbols supports only Text and Json formats.");
        }
    }

    public static void Format(InspectReport report, ReportFormat format, TextWriter writer, PathRedactor? redactor = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        switch (format)
        {
            case ReportFormat.Text:
                InspectReportRenderer.RenderText(report, writer, redactor: redactor);
                break;
            case ReportFormat.Json:
                InspectReportRenderer.RenderJson(report, writer, redactor: redactor);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(format), format, "inspect supports only Text and Json formats.");
        }
    }

    internal static string GetCertaintyHeadingTitle(DiagnosticCertainty certainty) =>
        certainty switch
        {
            DiagnosticCertainty.ConfirmedTrap => "ConfirmedTrap — Must-Fix Runtime & Compile Traps",
            DiagnosticCertainty.ApiDiffHandoff => "ApiDiffHandoff — SPT 4.1 -> 5.0 API Relocations & Removals",
            _ => "ManualCheck — Dynamic & Environment Verification Notes",
        };

    internal static (string Summary, bool IsDegraded) BuildCheckScopeSummary(InspectReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return BuildInteropCheckScopeSummary(report.Capabilities);
    }

    internal static string? BuildUpstreamBaselineNotice(UpstreamBaselineDrift? drift)
    {
        if (drift is not { HasDrift: true })
        {
            return null;
        }

        var hasOlder = false;
        var hasNewer = false;
        var parts = new List<string>(drift.DriftedComponents.Count);

        foreach (var c in drift.DriftedComponents)
        {
            if (c.Relation == UpstreamVersionRelation.OlderThanBaseline)
            {
                hasOlder = true;
                parts.Add($"{c.PackageId} {c.LocalVersion} < {c.BaselineVersion}");
            }
            else if (c.Relation == UpstreamVersionRelation.NewerThanBaseline)
            {
                hasNewer = true;
                parts.Add($"{c.PackageId} {c.LocalVersion} > {c.BaselineVersion}");
            }
        }

        if (parts.Count == 0)
        {
            return null;
        }

        var guidance = (hasOlder, hasNewer) switch
        {
            (true, false) => "local SPT 5.0 is older than doctor baseline; results still apply, but runtime behavior may differ — update SPT 5.0 when ready",
            (false, true) => "local SPT 5.0 is newer than doctor baseline; results still apply, but rule coverage may lag — check for a newer spt-il2cpp-doctor release",
            _ => "local SPT 5.0 differs from doctor baseline; results still apply, but rule assumptions may differ — check SPT 5.0 and spt-il2cpp-doctor updates",
        };

        return $"{string.Join(", ", parts)} ({guidance}).";
    }

    internal static (string Summary, bool IsDegraded) BuildCheckScopeSummary(DoctorReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var cap = report.Capabilities;
        var scopeState = report.GetCheckScopeState();
        var isDegraded = scopeState != CheckScopeState.Full;

        if (string.Equals(report.Command, "check-project", StringComparison.OrdinalIgnoreCase))
        {
            if (!cap.InteropAssembliesLoaded)
            {
                return (
                    "Project & manifest checks only (no SPT 5.0 interop loaded; binary and native checks not run by check-project).",
                    isDegraded);
            }

            return cap.ReferenceStubsOnly
                ? ("Project & manifest checks with SPT 5.0 reference stubs (binary and native checks not run by check-project).", isDegraded)
                : ("Project & manifest checks with SPT 5.0 interop metadata (binary and native checks not run by check-project).", isDegraded);
        }

        if (string.Equals(report.Command, "diff-api", StringComparison.OrdinalIgnoreCase))
        {
            return scopeState switch
            {
                CheckScopeState.DegradedNoInterop => (
                    cap.DetectedInstallKind switch
                    {
                        SptInstallKind.Spt4Mono => "Degraded — --spt-dir points to an SPT 4.1 Mono install (EscapeFromTarkov_Data/Managed found, no BepInEx/interop); pass that path to --spt4-dir and point --spt-dir (or $env:SPT_DIR) at your SPT 5.0 IL2CPP install.",
                        SptInstallKind.UnlaunchedSpt5Il2Cpp => "Degraded — unlaunched SPT 5.0 IL2CPP install detected (GameAssembly.dll found, but BepInEx/interop has not been generated yet); launch SPT 5.0 once so Il2CppInterop generates BepInEx/interop DLLs, then re-run with --spt-dir (or $env:SPT_DIR).",
                        _ => "Degraded — no SPT 5.0 interop assemblies loaded; pass --spt-dir <SPT root> (or $env:SPT_DIR) to diff against SPT 5.0 APIs.",
                    },
                    isDegraded),
                CheckScopeState.PartialReferenceStubs => (
                    "Partial SPT 5.0 API diff (reference stubs only; pass full --spt-dir <SPT root> (or $env:SPT_DIR) for runtime BepInEx/interop DLLs).",
                    isDegraded),
                _ => ("Full SPT 5.0 API diff (interop assemblies loaded).", isDegraded),
            };
        }

        if (scopeState == CheckScopeState.PartialUnbuiltProject)
        {
            return report.HasMatchedRule(RuleIds.UnbuiltProjectAssembly)
                ? ("Partial SPT 5.0 checks (interop DLLs loaded; no compiled mod .dll found — run 'dotnet build' for compiled-IL, diff-api, and bin/-sibling shadow checks; pass full --spt-dir (or $env:SPT_DIR) for MethodAddressToToken.db and GameAssembly.dll .pdata checks).", isDegraded)
                : ("Partial SPT 5.0 checks (interop DLLs loaded; no compiled mod .dll scanned — build a client .dll for compiled-IL, diff-api, and bin/-sibling shadow checks).", isDegraded);
        }

        return BuildInteropCheckScopeSummary(cap);
    }

    private static (string Summary, bool IsDegraded) BuildInteropCheckScopeSummary(ScanCapabilities cap)
    {
        if (!cap.InteropAssembliesLoaded)
        {
            if (cap.DetectedInstallKind == SptInstallKind.Spt4Mono)
            {
                return ("Degraded — --spt-dir points to an SPT 4.1 Mono install (EscapeFromTarkov_Data/Managed found, no BepInEx/interop); pass that path to --spt4-dir and point --spt-dir (or $env:SPT_DIR) at your SPT 5.0 IL2CPP install.", true);
            }

            if (cap.DetectedInstallKind == SptInstallKind.UnlaunchedSpt5Il2Cpp)
            {
                return ("Degraded — unlaunched SPT 5.0 IL2CPP install detected (GameAssembly.dll found, but BepInEx/interop has not been generated yet); launch SPT 5.0 once so Il2CppInterop generates BepInEx/interop DLLs, then re-run with --spt-dir (or $env:SPT_DIR).", true);
            }

            var loadedMaps = FormatLoadedNativeMaps(cap.MethodAddressDbLoaded, cap.PdataLoaded);
            return loadedMaps is null
                ? ("Degraded — no SPT 5.0 interop loaded; pass --spt-dir <SPT root> (or $env:SPT_DIR) for interop, MethodAddressToToken.db, and GameAssembly.dll .pdata checks.", true)
                : ($"Degraded — no SPT 5.0 interop assemblies loaded ({loadedMaps} found, but BepInEx/interop DLLs missing; launch SPT 5.0 once or pass --spt-dir (or $env:SPT_DIR) with interop DLLs).", true);
        }

        if (cap.ReferenceStubsOnly)
        {
            var loadedMaps = FormatLoadedNativeMaps(cap.MethodAddressDbLoaded, cap.PdataLoaded);
            var missingMaps = FormatMissingNativeMaps(cap.MethodAddressDbLoaded, cap.PdataLoaded);

            if (loadedMaps is null)
            {
                return ("Partial SPT 5.0 checks (reference stubs only; MethodAddressToToken.db and GameAssembly.dll .pdata not loaded — pass full --spt-dir <SPT root> (or $env:SPT_DIR) for runtime interop and inlining checks).", true);
            }

            if (missingMaps is null)
            {
                return ($"Partial SPT 5.0 checks (reference stubs only with {loadedMaps}; pass full --spt-dir <SPT root> (or $env:SPT_DIR) for runtime BepInEx/interop DLLs).", true);
            }

            return ($"Partial SPT 5.0 checks (reference stubs only with {loadedMaps}; {missingMaps} not loaded — pass full --spt-dir <SPT root> (or $env:SPT_DIR) for runtime interop and native checks).", true);
        }

        if (cap.MethodAddressDbLoaded && cap.PdataLoaded)
        {
            return ("Full SPT 5.0 checks (interop DLLs, MethodAddressToToken.db, and GameAssembly.dll .pdata).", false);
        }

        if (cap.MethodAddressDbLoaded)
        {
            return ("Partial SPT 5.0 checks (interop DLLs and MethodAddressToToken.db; GameAssembly.dll .pdata not loaded — leaf-function inlining checks skipped).", true);
        }

        if (cap.PdataLoaded)
        {
            return ("Partial SPT 5.0 checks (interop DLLs and GameAssembly.dll .pdata; MethodAddressToToken.db not loaded — shared native RVA checks skipped).", true);
        }

        return ("Partial SPT 5.0 checks (interop DLLs only; MethodAddressToToken.db and GameAssembly.dll .pdata not loaded — pass full --spt-dir <SPT root> (or $env:SPT_DIR) for RVA and inlining checks).", true);
    }

    internal static string BuildPatchResolutionSummary(PatchResolutionSummary pr, ScanCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(pr);
        ArgumentNullException.ThrowIfNull(capabilities);

        if (pr.TotalPatches == 0)
        {
            return "0 Harmony patches found.";
        }

        var pct = (pr.ResolutionRate * 100.0).ToString("F1", CultureInfo.InvariantCulture);
        var nativePart = capabilities.MethodAddressDbLoaded || pr.MatchedMethodAddressDbPatches > 0
            ? string.Create(CultureInfo.InvariantCulture, $", {pr.MatchedMethodAddressDbPatches} verified in native RVA map")
            : " (native RVA map not loaded)";

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{pr.ResolvedPatches}/{pr.TotalPatches} resolved ({pct}%) — {pr.UnresolvedDynamicPatches} dynamic, {pr.MissingTargetPatches} missing{nativePart}");
    }

    private static string? FormatLoadedNativeMaps(bool methodDbLoaded, bool pdataLoaded) =>
        (methodDbLoaded, pdataLoaded) switch
        {
            (true, true) => "MethodAddressToToken.db and GameAssembly.dll .pdata",
            (true, false) => "MethodAddressToToken.db",
            (false, true) => "GameAssembly.dll .pdata",
            _ => null,
        };

    private static string? FormatMissingNativeMaps(bool methodDbLoaded, bool pdataLoaded) =>
        (methodDbLoaded, pdataLoaded) switch
        {
            (false, false) => "MethodAddressToToken.db and GameAssembly.dll .pdata",
            (false, true) => "MethodAddressToToken.db",
            (true, false) => "GameAssembly.dll .pdata",
            _ => null,
        };

    internal static string? BuildTopRulesSummary(DoctorReport report, int maxShown = 8)
    {
        if (report.TotalDiagnostics <= 0 || report.MatchedRuleCounts.Count == 0)
        {
            return null;
        }

        var ordered = report.MatchedRuleCounts
            .OrderByDescending(static kv => kv.Value)
            .ThenBy(static kv => GetRuleCertaintyDisplayOrder(kv.Key))
            .ThenBy(static kv => kv.Key, StringComparer.Ordinal)
            .ToArray();

        var shown = ordered
            .Take(maxShown)
            .Select(static kv => $"{kv.Key} ({kv.Value.ToString(CultureInfo.InvariantCulture)})");

        var remaining = ordered.Length - Math.Min(ordered.Length, maxShown);
        return remaining > 0
            ? $"{string.Join(", ", shown)} (+{remaining.ToString(CultureInfo.InvariantCulture)} more)"
            : string.Join(", ", shown);
    }

    internal static string? BuildMultiAssemblySummaryLine(DoctorReport report, int maxShown = 5)
    {
        if (report.AssemblySummary is not { } summary)
        {
            return null;
        }

        var clean = summary.CleanAssemblies.ToString(CultureInfo.InvariantCulture);
        var broken = summary.BrokenAssemblies.ToString(CultureInfo.InvariantCulture);
        if (summary.BrokenAssemblies == 0)
        {
            return $"{clean} clean, 0 broken ({summary.TotalAssemblies.ToString(CultureInfo.InvariantCulture)} assemblies)";
        }

        var shown = summary.BrokenEntries
            .Take(maxShown)
            .Select(static e => $"{e.AssemblyName} ({e.IssueCount.ToString(CultureInfo.InvariantCulture)})");
        var remaining = summary.BrokenEntries.Count - Math.Min(summary.BrokenEntries.Count, maxShown);
        var moreSuffix = remaining > 0
            ? $" (+{remaining.ToString(CultureInfo.InvariantCulture)} more)"
            : string.Empty;

        return $"{clean} clean, {broken} broken: {string.Join(", ", shown)}{moreSuffix}";
    }

    private static int GetRuleCertaintyDisplayOrder(string ruleId)
    {
        if (!RuleCatalog.TryGet(ruleId, out var desc))
        {
            return 3;
        }

        return desc.DefaultCertainty switch
        {
            DiagnosticCertainty.ConfirmedTrap => 0,
            DiagnosticCertainty.ApiDiffHandoff => 1,
            _ => 2,
        };
    }

    internal static string BuildOmittedPerRuleSummary(IReadOnlyList<DoctorDiagnostic> omitted)
    {
        return string.Join(
            ", ",
            omitted
                .GroupBy(static d => d.RuleId, StringComparer.Ordinal)
                .OrderByDescending(static g => g.Count())
                .ThenBy(static g => g.Key, StringComparer.Ordinal)
                .Select(static g => $"{g.Key}={g.Count().ToString(CultureInfo.InvariantCulture)}"));
    }

    internal static (string Status, string Next) BuildStatusAndNextFooter(DoctorReport report) =>
        report.GetStatusAndNextSummary();

    internal static string? FormatSymbol(string? typeName, string? memberName, string? assemblyName = null)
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

    internal static string BuildContextLabel(string assemblyName, string? source, string? target)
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

    internal static string? FormatClickableLocation(DoctorDiagnostic diagnostic, string normalizedRoot)
    {
        var rawPath = diagnostic.FilePath ?? diagnostic.AssemblyPath;
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return null;
        }

        var displayPath = TryGetRelativeForwardSlashPath(rawPath, normalizedRoot, out var relative)
            ? relative
            : NormalizeSlashPath(rawPath);

        if (diagnostic.Line is { } line and >= 1)
        {
            return diagnostic.Column is { } col and >= 1
                ? string.Create(CultureInfo.InvariantCulture, $"{displayPath}:{line}:{col}")
                : string.Create(CultureInfo.InvariantCulture, $"{displayPath}:{line}");
        }

        return displayPath;
    }

    internal static string ResolveEffectiveRootDirectory(DoctorReport report, string? explicitBaseDirectory)
    {
        if (!string.IsNullOrWhiteSpace(explicitBaseDirectory))
        {
            var trimmedExplicit = explicitBaseDirectory.Trim();
            return IsRootedCrossPlatformPath(trimmedExplicit)
                ? NormalizeSlashPath(trimmedExplicit)
                : NormalizeSlashPath(Path.GetFullPath(trimmedExplicit));
        }

        var candidatePaths = new List<string>();
        foreach (var scanned in report.ScannedAssemblies)
        {
            if (!string.IsNullOrWhiteSpace(scanned))
            {
                candidatePaths.Add(scanned);
            }
        }

        foreach (var d in report.Diagnostics)
        {
            var p = d.FilePath ?? d.AssemblyPath;
            if (!string.IsNullOrWhiteSpace(p))
            {
                candidatePaths.Add(p);
            }
        }

        return ResolveEffectiveRootDirectoryFromPaths(candidatePaths, explicitBaseDirectory: null);
    }

    internal static string ResolveEffectiveRootDirectoryFromPaths(
        IReadOnlyList<string> candidatePaths,
        string? explicitBaseDirectory,
        bool preferCurrentWorkingDirectory = true)
    {
        if (!string.IsNullOrWhiteSpace(explicitBaseDirectory))
        {
            var trimmedExplicit = explicitBaseDirectory.Trim();
            return IsRootedCrossPlatformPath(trimmedExplicit)
                ? NormalizeSlashPath(trimmedExplicit)
                : NormalizeSlashPath(Path.GetFullPath(trimmedExplicit));
        }

        var cwdNorm = NormalizeSlashPath(Directory.GetCurrentDirectory());
        if (candidatePaths.Count == 0)
        {
            return cwdNorm;
        }

        var rootedCandidates = candidatePaths
            .Select(NormalizeSlashPath)
            .Where(IsRootedCrossPlatformPath)
            .ToList();

        if (rootedCandidates.Count == 0)
        {
            return cwdNorm;
        }

        if (preferCurrentWorkingDirectory &&
            rootedCandidates.All(p => TryGetRelativeForwardSlashPath(p, cwdNorm, out _)))
        {
            return cwdNorm;
        }

        var candidateDirs = rootedCandidates
            .Select(GetDirectoryPortionNormalized)
            .ToList();

        var common = candidateDirs[0];
        for (var i = 1; i < candidateDirs.Count; i++)
        {
            if (!TryGetCommonRootedDirectory(common, candidateDirs[i], out var narrowed))
            {
                continue;
            }

            common = narrowed;
        }

        return common;
    }

    internal static bool TryGetRelativeForwardSlashPath(
        string rawTargetPath,
        string normalizedRootDir,
        out string relativePath)
    {
        relativePath = string.Empty;
        var normTarget = NormalizeSlashPath(rawTargetPath);
        if (string.IsNullOrWhiteSpace(normTarget))
        {
            return false;
        }

        if (!IsRootedCrossPlatformPath(normTarget))
        {
            var trimmedRel = normTarget.StartsWith("./", StringComparison.Ordinal) ? normTarget[2..] : normTarget;
            if (!ContainsParentTraversalSegment(trimmedRel))
            {
                relativePath = trimmedRel;
                return true;
            }

            return false;
        }

        if (!IsRootedCrossPlatformPath(normalizedRootDir))
        {
            return false;
        }

        var cmp = IsWindowsDrivePath(normalizedRootDir) || OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (string.Equals(normTarget, normalizedRootDir, cmp))
        {
            var lastSlash = normTarget.LastIndexOf('/');
            relativePath = lastSlash >= 0 && lastSlash + 1 < normTarget.Length
                ? normTarget[(lastSlash + 1)..]
                : ".";
            return true;
        }

        if (normalizedRootDir.EndsWith('/'))
        {
            if (normTarget.StartsWith(normalizedRootDir, cmp))
            {
                var slice = normTarget[normalizedRootDir.Length..];
                if (!string.IsNullOrEmpty(slice) && !ContainsParentTraversalSegment(slice))
                {
                    relativePath = slice;
                    return true;
                }
            }

            return false;
        }

        if (normTarget.Length > normalizedRootDir.Length &&
            normTarget.StartsWith(normalizedRootDir, cmp) &&
            normTarget[normalizedRootDir.Length] == '/')
        {
            var slice = normTarget[(normalizedRootDir.Length + 1)..];
            if (!string.IsNullOrEmpty(slice) && !ContainsParentTraversalSegment(slice))
            {
                relativePath = slice;
                return true;
            }
        }

        return false;
    }

    internal static bool IsWindowsDrivePath(string path) =>
        path.Length >= 2 &&
        char.IsAsciiLetter(path[0]) &&
        path[1] == ':' &&
        (path.Length == 2 || path[2] is '/' or '\\');

    internal static bool IsRootedCrossPlatformPath(string path) =>
        path.StartsWith('/') || IsWindowsDrivePath(path);

    internal static string NormalizeSlashPath(string rawPath)
    {
        var s = rawPath.Trim().Replace('\\', '/');
        while (s.Contains("//", StringComparison.Ordinal))
        {
            s = s.Replace("//", "/", StringComparison.Ordinal);
        }

        if (s.Length == 2 && IsWindowsDrivePath(s))
        {
            return $"{char.ToUpperInvariant(s[0])}:/";
        }

        if (s.Length == 3 && IsWindowsDrivePath(s) && s[2] == '/')
        {
            return $"{char.ToUpperInvariant(s[0])}:/";
        }

        if (s.Length > 1 && s.EndsWith('/'))
        {
            s = s.TrimEnd('/');
        }

        if (IsWindowsDrivePath(s))
        {
            s = $"{char.ToUpperInvariant(s[0])}{s[1..]}";
        }

        return s;
    }

    private static string GetDirectoryPortionNormalized(string normalizedRootedPath)
    {
        if (Directory.Exists(normalizedRootedPath))
        {
            return normalizedRootedPath;
        }

        if ((normalizedRootedPath.Length == 3 && IsWindowsDrivePath(normalizedRootedPath)) ||
            normalizedRootedPath == "/")
        {
            return normalizedRootedPath;
        }

        var lastSlash = normalizedRootedPath.LastIndexOf('/');
        if (lastSlash < 0)
        {
            return normalizedRootedPath;
        }

        if (lastSlash == 0)
        {
            return "/";
        }

        if (lastSlash == 2 && IsWindowsDrivePath(normalizedRootedPath))
        {
            return normalizedRootedPath[..3];
        }

        return normalizedRootedPath[..lastSlash];
    }

    private static bool TryGetCommonRootedDirectory(string dirA, string dirB, out string commonDir)
    {
        commonDir = dirA;
        var winA = IsWindowsDrivePath(dirA);
        var winB = IsWindowsDrivePath(dirB);
        if (winA != winB)
        {
            return false;
        }

        if (winA && char.ToUpperInvariant(dirA[0]) != char.ToUpperInvariant(dirB[0]))
        {
            return false;
        }

        var cmp = winA || OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        var prefixRoot = winA ? $"{char.ToUpperInvariant(dirA[0])}:/" : "/";
        var restA = dirA.Length > prefixRoot.Length
            ? dirA[prefixRoot.Length..].TrimStart('/').Split('/', StringSplitOptions.RemoveEmptyEntries)
            : [];
        var restB = dirB.Length > prefixRoot.Length
            ? dirB[prefixRoot.Length..].TrimStart('/').Split('/', StringSplitOptions.RemoveEmptyEntries)
            : [];

        var sharedCount = 0;
        var minLen = Math.Min(restA.Length, restB.Length);
        while (sharedCount < minLen && string.Equals(restA[sharedCount], restB[sharedCount], cmp))
        {
            sharedCount++;
        }

        commonDir = sharedCount == 0
            ? prefixRoot
            : (winA ? $"{prefixRoot[..2]}/{string.Join('/', restA.Take(sharedCount))}" : $"/{string.Join('/', restA.Take(sharedCount))}");
        return true;
    }

    private static bool ContainsParentTraversalSegment(string forwardSlashPath)
    {
        foreach (var seg in forwardSlashPath.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (seg == "..")
            {
                return true;
            }
        }

        return false;
    }
}
