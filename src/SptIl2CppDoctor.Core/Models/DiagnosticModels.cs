using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

[assembly: InternalsVisibleTo("SptIl2CppDoctor.Core.Tests")]

namespace SptIl2CppDoctor.Core.Models;

public enum DiagnosticSeverity
{
    Info = 0,
    Warning = 1,
    Error = 2,
}

public enum DiagnosticCertainty
{
    ConfirmedTrap = 0,
    ManualCheck = 1,
    ApiDiffHandoff = 2,
}

public enum ReportFormat
{
    Text = 0,
    Json = 1,
    Sarif = 2,
    Markdown = 3,
}

public enum FailOnThreshold
{
    None = 0,
    Error = 1,
    Warn = 2,
}

public sealed record RuleDescriptor(
    string Id,
    string Category,
    string ShortDescription,
    DiagnosticSeverity DefaultSeverity,
    DiagnosticCertainty DefaultCertainty,
    string DefaultRecommendedFix,
    string? HelpUri,
    string? BeforeSnippet = null,
    string? AfterSnippet = null);

public sealed record DoctorDiagnostic
{
    public DoctorDiagnostic(
        string RuleId,
        DiagnosticSeverity Severity,
        DiagnosticCertainty Certainty,
        string Message,
        string? RecommendedFix,
        string AssemblyName,
        string? AssemblyPath,
        string? SourceType,
        string? SourceMember,
        string? TargetAssembly,
        string? TargetType,
        string? TargetMember,
        string? FilePath = null,
        int? Line = null,
        int? Column = null,
        int? EndLine = null,
        string? Category = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(RuleId);
        ArgumentNullException.ThrowIfNull(Message);
        ArgumentNullException.ThrowIfNull(AssemblyName);

        if (Line is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(Line), Line, "Line must be 1-based (>= 1).");
        }

        if (Column is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(Column), Column, "Column must be 1-based (>= 1).");
        }

        if (EndLine is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(EndLine), EndLine, "EndLine must be 1-based (>= 1).");
        }

        this.RuleId = RuleId;
        this.Category = string.IsNullOrWhiteSpace(Category)
            ? RuleCatalog.GetOrCreate(RuleId, Severity, Certainty).Category
            : Category;
        this.Severity = Severity;
        this.Certainty = Certainty;
        this.Message = Message;
        this.RecommendedFix = RecommendedFix;
        this.AssemblyName = AssemblyName;
        this.AssemblyPath = string.IsNullOrWhiteSpace(AssemblyPath) ? null : AssemblyPath;
        if (this.AssemblyPath is not null && !this.AssemblyPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "AssemblyPath is reserved strictly for .dll binaries; use FilePath for .cs or manifest files.",
                nameof(AssemblyPath));
        }

        this.FilePath = string.IsNullOrWhiteSpace(FilePath) ? null : FilePath;
        this.Line = Line;
        this.Column = Column;
        this.EndLine = EndLine;
        this.SourceType = SourceType;
        this.SourceMember = SourceMember;
        this.TargetAssembly = TargetAssembly;
        this.TargetType = TargetType;
        this.TargetMember = TargetMember;
    }

    public string RuleId { get; init; }
    public string Category { get; init; }
    public DiagnosticSeverity Severity { get; init; }
    public DiagnosticCertainty Certainty { get; init; }
    public string Message { get; init; }
    public string? RecommendedFix { get; init; }
    public string AssemblyName { get; init; }
    public string? AssemblyPath { get; init; }
    public string? FilePath { get; init; }
    public int? Line { get; init; }
    public int? Column { get; init; }
    public int? EndLine { get; init; }
    public string? SourceType { get; init; }
    public string? SourceMember { get; init; }
    public string? TargetAssembly { get; init; }
    public string? TargetType { get; init; }
    public string? TargetMember { get; init; }
}

public enum SptInstallKind
{
    Unknown = 0,
    Spt5Il2Cpp = 1,
    Spt4Mono = 2,
    UnlaunchedSpt5Il2Cpp = 3,
}

public sealed record ScanCapabilities(
    bool InteropAssembliesLoaded,
    bool ReferenceStubsOnly,
    bool MethodAddressDbLoaded,
    bool PdataLoaded,
    [property: JsonIgnore] SptInstallKind DetectedInstallKind = SptInstallKind.Unknown);

public enum UpstreamVersionRelation
{
    Match = 0,
    OlderThanBaseline = 1,
    NewerThanBaseline = 2,
}

public sealed record UpstreamBaselineComponentDrift(
    string PackageId,
    string LocalRelativePath,
    string BaselineVersion,
    string LocalVersion,
    UpstreamVersionRelation Relation);

public sealed record UpstreamBaselineDrift(
    IReadOnlyList<UpstreamBaselineComponentDrift> DriftedComponents)
{
    public static UpstreamBaselineDrift Empty { get; } = new([]);

    public bool HasDrift => DriftedComponents.Count > 0;
}

public sealed record PatchResolutionSummary(
    int TotalPatches,
    int ResolvedPatches,
    int UnresolvedDynamicPatches,
    int MissingTargetPatches,
    int MatchedMethodAddressDbPatches)
{
    public double ResolutionRate =>
        TotalPatches == 0 ? 1.0 : (double)ResolvedPatches / TotalPatches;
}

public sealed record AssemblyHealthEntry(
    string AssemblyName,
    string? AssemblyPath,
    int IssueCount);

public sealed record MultiAssemblySummary(
    int TotalAssemblies,
    int CleanAssemblies,
    int BrokenAssemblies,
    IReadOnlyList<AssemblyHealthEntry> BrokenEntries);

internal enum CheckScopeState
{
    Full,
    DegradedNoInterop,
    PartialReferenceStubs,
    PartialUnbuiltProject,
    PartialMissingNativeMaps,
}

public sealed class DoctorReport
{
    public static string CurrentToolVersion { get; } = ResolveCurrentToolVersion(
        typeof(DoctorReport).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
        typeof(DoctorReport).Assembly.GetName().Version);

    private readonly Dictionary<string, int> _matchedRuleCounts;
    private readonly bool _hasNumberedMissingMember;

    public DoctorReport(
        string Command,
        IReadOnlyList<string> ScannedAssemblies,
        ScanCapabilities Capabilities,
        PatchResolutionSummary? PatchResolution,
        IReadOnlyList<DoctorDiagnostic> Diagnostics,
        int SchemaVersion = SchemaConstants.CurrentSchemaVersion,
        string? ToolVersion = null,
        UpstreamBaselineDrift? UpstreamBaseline = null,
        int SuppressedInSourceCount = 0,
        bool Spt4EnrichmentActive = false,
        IReadOnlyList<string>? FreshnessNotices = null)
    {
        ArgumentNullException.ThrowIfNull(Command);
        ArgumentNullException.ThrowIfNull(ScannedAssemblies);
        ArgumentNullException.ThrowIfNull(Capabilities);
        ArgumentNullException.ThrowIfNull(Diagnostics);
        if (SuppressedInSourceCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(SuppressedInSourceCount), SuppressedInSourceCount, "SuppressedInSourceCount must be >= 0.");
        }

        this.Command = Command;
        this.ScannedAssemblies = ScannedAssemblies;
        this.Capabilities = Capabilities;
        this.PatchResolution = PatchResolution;
        this.Diagnostics = Diagnostics;
        this.SchemaVersion = SchemaVersion;
        this.ToolVersion = string.IsNullOrWhiteSpace(ToolVersion) ? CurrentToolVersion : ToolVersion;
        this.UpstreamBaseline = UpstreamBaseline;
        this.SuppressedInSourceCount = SuppressedInSourceCount;
        this.Spt4EnrichmentActive = Spt4EnrichmentActive;
        this.FreshnessNotices = FreshnessNotices ?? [];
        TotalDiagnostics = Diagnostics.Count;
        OmittedDiagnostics = 0;
        _matchedRuleCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var d in Diagnostics)
        {
            _matchedRuleCounts[d.RuleId] = _matchedRuleCounts.TryGetValue(d.RuleId, out var c) ? c + 1 : 1;
            if (IsNumberedMissingDiagnostic(d))
            {
                _hasNumberedMissingMember = true;
            }

            switch (d.Severity)
            {
                case DiagnosticSeverity.Error:
                    ErrorCount++;
                    break;
                case DiagnosticSeverity.Warning:
                    WarningCount++;
                    break;
                default:
                    InfoCount++;
                    break;
            }

            switch (d.Certainty)
            {
                case DiagnosticCertainty.ConfirmedTrap:
                    ConfirmedTrapCount++;
                    break;
                case DiagnosticCertainty.ManualCheck:
                    ManualCheckCount++;
                    break;
                case DiagnosticCertainty.ApiDiffHandoff:
                    ApiDiffHandoffCount++;
                    break;
            }
        }

        AssemblySummary = ComputeMultiAssemblySummary(ScannedAssemblies, Diagnostics);
    }

    private DoctorReport(
        string command,
        IReadOnlyList<string> scannedAssemblies,
        ScanCapabilities capabilities,
        PatchResolutionSummary? patchResolution,
        IReadOnlyList<DoctorDiagnostic> diagnostics,
        int schemaVersion,
        string toolVersion,
        int totalDiagnostics,
        int omittedDiagnostics,
        int errorCount,
        int warningCount,
        int infoCount,
        int confirmedTrapCount,
        int manualCheckCount,
        int apiDiffHandoffCount,
        Dictionary<string, int> matchedRuleCounts,
        UpstreamBaselineDrift? upstreamBaseline,
        bool isFiltered,
        int filteredOutDiagnostics,
        int suppressedInSourceCount,
        int baselinedDiagnosticsCount,
        bool spt4EnrichmentActive,
        bool hasNumberedMissingMember,
        IReadOnlyList<string> freshnessNotices,
        MultiAssemblySummary? assemblySummary)
    {
        Command = command;
        ScannedAssemblies = scannedAssemblies;
        Capabilities = capabilities;
        PatchResolution = patchResolution;
        Diagnostics = diagnostics;
        SchemaVersion = schemaVersion;
        ToolVersion = toolVersion;
        TotalDiagnostics = totalDiagnostics;
        OmittedDiagnostics = omittedDiagnostics;
        ErrorCount = errorCount;
        WarningCount = warningCount;
        InfoCount = infoCount;
        ConfirmedTrapCount = confirmedTrapCount;
        ManualCheckCount = manualCheckCount;
        ApiDiffHandoffCount = apiDiffHandoffCount;
        _matchedRuleCounts = matchedRuleCounts;
        UpstreamBaseline = upstreamBaseline;
        IsFiltered = isFiltered;
        FilteredOutDiagnostics = filteredOutDiagnostics;
        SuppressedInSourceCount = suppressedInSourceCount;
        BaselinedDiagnosticsCount = baselinedDiagnosticsCount;
        Spt4EnrichmentActive = spt4EnrichmentActive;
        _hasNumberedMissingMember = hasNumberedMissingMember;
        FreshnessNotices = freshnessNotices;
        AssemblySummary = assemblySummary;
    }

    public int SchemaVersion { get; }
    public string ToolVersion { get; }
    public string Command { get; }
    public IReadOnlyList<string> ScannedAssemblies { get; }
    public ScanCapabilities Capabilities { get; }
    public PatchResolutionSummary? PatchResolution { get; }
    public IReadOnlyList<DoctorDiagnostic> Diagnostics { get; }
    [JsonIgnore]
    public UpstreamBaselineDrift? UpstreamBaseline { get; }
    [JsonIgnore]
    public bool IsFiltered { get; }
    [JsonIgnore]
    public int FilteredOutDiagnostics { get; }
    [JsonIgnore]
    public int SuppressedInSourceCount { get; }
    [JsonIgnore]
    public int BaselinedDiagnosticsCount { get; }
    [JsonIgnore]
    public bool Spt4EnrichmentActive { get; }
    [JsonIgnore]
    public IReadOnlyList<string> FreshnessNotices { get; }
    [JsonIgnore]
    public MultiAssemblySummary? AssemblySummary { get; }
    [JsonIgnore]
    public IReadOnlyDictionary<string, int> MatchedRuleCounts => _matchedRuleCounts;
    [JsonIgnore]
    public bool HasNumberedMissingMember => _hasNumberedMissingMember;

    public int TotalDiagnostics { get; }
    public int ReturnedDiagnostics => Diagnostics.Count;
    public int OmittedDiagnostics { get; }
    public int ErrorCount { get; }
    public int WarningCount { get; }
    public int InfoCount { get; }
    public int ConfirmedTrapCount { get; }
    public int ManualCheckCount { get; }
    public int ApiDiffHandoffCount { get; }

    public bool BreachesThreshold(FailOnThreshold threshold) =>
        threshold switch
        {
            FailOnThreshold.Error => ErrorCount > 0,
            FailOnThreshold.Warn => ErrorCount > 0 || WarningCount > 0,
            _ => false,
        };

    internal CheckScopeState GetCheckScopeState()
    {
        if (string.Equals(Command, "check-project", StringComparison.OrdinalIgnoreCase))
        {
            return CheckScopeState.Full;
        }

        if (string.Equals(Command, "diff-api", StringComparison.OrdinalIgnoreCase))
        {
            if (!Capabilities.InteropAssembliesLoaded)
            {
                return CheckScopeState.DegradedNoInterop;
            }

            return Capabilities.ReferenceStubsOnly
                ? CheckScopeState.PartialReferenceStubs
                : CheckScopeState.Full;
        }

        if (!Capabilities.InteropAssembliesLoaded)
        {
            return CheckScopeState.DegradedNoInterop;
        }

        if (Capabilities.ReferenceStubsOnly)
        {
            return CheckScopeState.PartialReferenceStubs;
        }

        if (!Capabilities.MethodAddressDbLoaded && !Capabilities.PdataLoaded)
        {
            var hasCompiledDll = PatchResolution is not null ||
                                 ScannedAssemblies.Any(static p => p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
            if (!hasCompiledDll && ScannedAssemblies.Count > 0)
            {
                return CheckScopeState.PartialUnbuiltProject;
            }
        }

        if (!Capabilities.MethodAddressDbLoaded || !Capabilities.PdataLoaded)
        {
            return CheckScopeState.PartialMissingNativeMaps;
        }

        return CheckScopeState.Full;
    }

    public (string Status, string Next) GetStatusAndNextSummary()
    {
        if (TotalDiagnostics == 0)
        {
            var scopeState = GetCheckScopeState();
            var isDiffApi = string.Equals(Command, "diff-api", StringComparison.OrdinalIgnoreCase);

            var degradedSuffix = scopeState switch
            {
                CheckScopeState.Full => string.Empty,
                CheckScopeState.PartialUnbuiltProject =>
                    " and run 'dotnet build' so compiled-IL, diff-api, and bin/-sibling shadow checks run",
                CheckScopeState.DegradedNoInterop => isDiffApi
                    ? " and pass '--spt-dir <SPT root>' (or $env:SPT_DIR) to diff against SPT 5.0 APIs"
                    : " and pass '--spt-dir <SPT root>' (or $env:SPT_DIR) for full interop/native checks",
                CheckScopeState.PartialReferenceStubs => isDiffApi
                    ? " and pass full '--spt-dir <SPT root>' (or $env:SPT_DIR) for runtime BepInEx/interop DLLs"
                    : " and pass full '--spt-dir <SPT root>' (or $env:SPT_DIR) for runtime BepInEx/interop DLLs and native checks",
                _ => " and pass full '--spt-dir <SPT root>' (or $env:SPT_DIR) for complete native RVA and inlining checks",
            };

            if (BaselinedDiagnosticsCount > 0)
            {
                var baselined = BaselinedDiagnosticsCount.ToString(CultureInfo.InvariantCulture);
                if (IsFiltered && FilteredOutDiagnostics > 0)
                {
                    var hidden = FilteredOutDiagnostics.ToString(CultureInfo.InvariantCulture);
                    var totalSuppressed = (BaselinedDiagnosticsCount + FilteredOutDiagnostics).ToString(CultureInfo.InvariantCulture);
                    return (
                        $"BASELINE CLEAN (0 new matching diagnostics; {baselined} baselined, {hidden} other diagnostic(s) hidden by filter).",
                        $"Re-run without --baseline or --certainty/--rule/--exclude-rule filters to review all {totalSuppressed} suppressed diagnostic(s){degradedSuffix}.");
                }

                return (
                    $"BASELINE CLEAN (0 new diagnostics; {baselined} existing diagnostic(s) matched baseline).",
                    $"Re-run without --baseline to review the {baselined} existing baselined diagnostic(s){degradedSuffix}.");
            }

            if (IsFiltered && FilteredOutDiagnostics > 0)
            {
                var hidden = FilteredOutDiagnostics.ToString(CultureInfo.InvariantCulture);
                return (
                    $"FILTERED CLEAN (0 matching diagnostics; {hidden} other diagnostic(s) hidden by filter).",
                    $"Re-run without --certainty/--rule/--exclude-rule filters to review all {hidden} hidden diagnostic(s){degradedSuffix}.");
            }

            var targetCount = ScannedAssemblies.Count.ToString(CultureInfo.InvariantCulture);

            switch (scopeState)
            {
                case CheckScopeState.DegradedNoInterop:
                    return isDiffApi
                        ? (
                            $"PARTIAL CLEAN (0 diagnostics across {targetCount} target(s); SPT 5.0 interop assemblies not loaded).",
                            "Re-run with '--spt-dir <SPT root>' to diff against SPT 5.0 APIs.")
                        : (
                            $"PARTIAL CLEAN (0 diagnostics across {targetCount} target(s); SPT 5.0 interop/native checks skipped).",
                            "Re-run with '--spt-dir <SPT root>' to run interop signature, [InlinedInto], MethodAddressToToken.db, and GameAssembly.dll .pdata checks.");

                case CheckScopeState.PartialReferenceStubs:
                    return (
                        $"PARTIAL CLEAN (0 diagnostics across {targetCount} target(s); SPT 5.0 reference stubs only).",
                        isDiffApi
                            ? "Re-run with full '--spt-dir <SPT root>' for runtime BepInEx/interop DLLs."
                            : "Re-run with full '--spt-dir <SPT root>' for runtime BepInEx/interop DLLs and native checks.");

                case CheckScopeState.PartialUnbuiltProject:
                    return (
                        $"PARTIAL CLEAN (0 diagnostics across {targetCount} target(s); no compiled mod .dll scanned).",
                        "Run 'dotnet build' so compiled-IL, diff-api, and bin/-sibling shadow checks run.");

                case CheckScopeState.PartialMissingNativeMaps:
                {
                    var (missingMaps, missingChecks) = (!Capabilities.MethodAddressDbLoaded, !Capabilities.PdataLoaded) switch
                    {
                        (true, true) => ("MethodAddressToToken.db and GameAssembly.dll .pdata", "shared native RVA and leaf-function inlining checks"),
                        (true, false) => ("MethodAddressToToken.db", "shared native RVA checks"),
                        _ => ("GameAssembly.dll .pdata", "leaf-function inlining checks"),
                    };
                    return (
                        $"PARTIAL CLEAN (0 diagnostics across {targetCount} target(s); {missingMaps} not loaded).",
                        $"Re-run with full '--spt-dir <SPT root>' to run {missingChecks}.");
                }

                default:
                    return (
                        $"CLEAN (0 diagnostics across {targetCount} target(s)).",
                        "Run the 6-item post-scan runtime checklist in game (BepInEx/LogOutput.log, asset bundles, worker threads, dynamic patches, raid-scoped static caches).");
            }
        }

        var spt4AutoMapHint = !Spt4EnrichmentActive && _hasNumberedMissingMember
            ? " Pass --spt4-dir <SPT 4.1 root> (or set $env:SPT4_DIR) to auto-map numbered method_N/smethod_N targets inline."
            : string.Empty;

        if (ConfirmedTrapCount > 0)
        {
            return (
                $"ACTION REQUIRED ({ConfirmedTrapCount} ConfirmedTrap, {ApiDiffHandoffCount} ApiDiffHandoff, {ManualCheckCount} ManualCheck).",
                $"Fix ConfirmedTrap findings first, then re-run 'spt-il2cpp-doctor {Command}' to verify zero traps remain.{spt4AutoMapHint}");
        }

        if (ApiDiffHandoffCount > 0)
        {
            return (
                $"API MIGRATION NEEDED (0 ConfirmedTrap, {ApiDiffHandoffCount} ApiDiffHandoff, {ManualCheckCount} ManualCheck).",
                $"Migrate relocated or removed 4.1 types and members (use 'spt-il2cpp-doctor map-symbols' for numbered method_N targets), then recompile for net10.0.{spt4AutoMapHint}");
        }

        var nextManual = HasMatchedRule(RuleIds.UnbuiltProjectAssembly)
            ? "Run 'dotnet build' so compiled-IL, diff-api, and bin/-sibling shadow checks run, and verify ManualCheck items in BepInEx/LogOutput.log."
            : HasMatchedRule(RuleIds.CiDegradedMode)
                ? "Re-run locally with '--spt-dir <SPT root>' to verify interop signatures, [InlinedInto], and shared native RVAs."
                : "Verify dynamic patch targets in BepInEx/LogOutput.log at SPT 5.0 startup.";

        return (
            $"PASS WITH MANUAL CHECKS (0 ConfirmedTrap, 0 ApiDiffHandoff, {ManualCheckCount} ManualCheck).",
            nextManual);
    }

    public bool HasMatchedRule(string ruleId) =>
        !string.IsNullOrWhiteSpace(ruleId) && _matchedRuleCounts.ContainsKey(ruleId);

    public DoctorReport WithSpt4EnrichmentActive(bool active)
    {
        if (Spt4EnrichmentActive == active)
        {
            return this;
        }

        return new DoctorReport(
            command: Command,
            scannedAssemblies: ScannedAssemblies,
            capabilities: Capabilities,
            patchResolution: PatchResolution,
            diagnostics: Diagnostics,
            schemaVersion: SchemaVersion,
            toolVersion: ToolVersion,
            totalDiagnostics: TotalDiagnostics,
            omittedDiagnostics: OmittedDiagnostics,
            errorCount: ErrorCount,
            warningCount: WarningCount,
            infoCount: InfoCount,
            confirmedTrapCount: ConfirmedTrapCount,
            manualCheckCount: ManualCheckCount,
            apiDiffHandoffCount: ApiDiffHandoffCount,
            matchedRuleCounts: _matchedRuleCounts,
            upstreamBaseline: UpstreamBaseline,
            isFiltered: IsFiltered,
            filteredOutDiagnostics: FilteredOutDiagnostics,
            suppressedInSourceCount: SuppressedInSourceCount,
            baselinedDiagnosticsCount: BaselinedDiagnosticsCount,
            spt4EnrichmentActive: active,
            hasNumberedMissingMember: _hasNumberedMissingMember,
            freshnessNotices: FreshnessNotices,
            assemblySummary: AssemblySummary);
    }

    internal DoctorReport WithRedactedContent(
        IReadOnlyList<string> redactedScannedAssemblies,
        IReadOnlyList<DoctorDiagnostic> redactedDiagnostics,
        IReadOnlyList<string> redactedFreshnessNotices,
        MultiAssemblySummary? redactedAssemblySummary) =>
        new(
            command: Command,
            scannedAssemblies: redactedScannedAssemblies,
            capabilities: Capabilities,
            patchResolution: PatchResolution,
            diagnostics: redactedDiagnostics,
            schemaVersion: SchemaVersion,
            toolVersion: ToolVersion,
            totalDiagnostics: TotalDiagnostics,
            omittedDiagnostics: OmittedDiagnostics,
            errorCount: ErrorCount,
            warningCount: WarningCount,
            infoCount: InfoCount,
            confirmedTrapCount: ConfirmedTrapCount,
            manualCheckCount: ManualCheckCount,
            apiDiffHandoffCount: ApiDiffHandoffCount,
            matchedRuleCounts: _matchedRuleCounts,
            upstreamBaseline: UpstreamBaseline,
            isFiltered: IsFiltered,
            filteredOutDiagnostics: FilteredOutDiagnostics,
            suppressedInSourceCount: SuppressedInSourceCount,
            baselinedDiagnosticsCount: BaselinedDiagnosticsCount,
            spt4EnrichmentActive: Spt4EnrichmentActive,
            hasNumberedMissingMember: _hasNumberedMissingMember,
            freshnessNotices: redactedFreshnessNotices,
            assemblySummary: redactedAssemblySummary);

    internal DoctorReport WithBaselineApplied(
        IReadOnlyList<DoctorDiagnostic> remainingDiagnostics,
        int baselinedDiagnosticsCount)
    {
        ArgumentNullException.ThrowIfNull(remainingDiagnostics);
        if (baselinedDiagnosticsCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(baselinedDiagnosticsCount), baselinedDiagnosticsCount, "BaselinedDiagnosticsCount must be >= 0.");
        }

        var matchedRuleCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var errorCount = 0;
        var warningCount = 0;
        var infoCount = 0;
        var confirmedTrapCount = 0;
        var manualCheckCount = 0;
        var apiDiffHandoffCount = 0;
        var hasNumberedMissing = false;

        foreach (var d in remainingDiagnostics)
        {
            matchedRuleCounts[d.RuleId] = matchedRuleCounts.TryGetValue(d.RuleId, out var c) ? c + 1 : 1;
            if (IsNumberedMissingDiagnostic(d))
            {
                hasNumberedMissing = true;
            }

            switch (d.Severity)
            {
                case DiagnosticSeverity.Error:
                    errorCount++;
                    break;
                case DiagnosticSeverity.Warning:
                    warningCount++;
                    break;
                default:
                    infoCount++;
                    break;
            }

            switch (d.Certainty)
            {
                case DiagnosticCertainty.ConfirmedTrap:
                    confirmedTrapCount++;
                    break;
                case DiagnosticCertainty.ManualCheck:
                    manualCheckCount++;
                    break;
                case DiagnosticCertainty.ApiDiffHandoff:
                    apiDiffHandoffCount++;
                    break;
            }
        }

        return new DoctorReport(
            command: Command,
            scannedAssemblies: ScannedAssemblies,
            capabilities: Capabilities,
            patchResolution: PatchResolution,
            diagnostics: remainingDiagnostics,
            schemaVersion: SchemaVersion,
            toolVersion: ToolVersion,
            totalDiagnostics: remainingDiagnostics.Count,
            omittedDiagnostics: 0,
            errorCount: errorCount,
            warningCount: warningCount,
            infoCount: infoCount,
            confirmedTrapCount: confirmedTrapCount,
            manualCheckCount: manualCheckCount,
            apiDiffHandoffCount: apiDiffHandoffCount,
            matchedRuleCounts: matchedRuleCounts,
            upstreamBaseline: UpstreamBaseline,
            isFiltered: IsFiltered,
            filteredOutDiagnostics: FilteredOutDiagnostics,
            suppressedInSourceCount: SuppressedInSourceCount,
            baselinedDiagnosticsCount: BaselinedDiagnosticsCount + baselinedDiagnosticsCount,
            spt4EnrichmentActive: Spt4EnrichmentActive,
            hasNumberedMissingMember: hasNumberedMissing,
            freshnessNotices: FreshnessNotices,
            assemblySummary: ComputeMultiAssemblySummary(ScannedAssemblies, remainingDiagnostics));
    }

    public DoctorReport Slice(
        IReadOnlySet<DiagnosticCertainty>? certainties = null,
        IReadOnlySet<string>? ruleIds = null,
        int? limit = null,
        IReadOnlySet<string>? excludeRuleIds = null)
    {
        if (limit is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), limit, "Limit must be non-negative (>= 0).");
        }

        var filterCertainties = certainties is { Count: > 0 } ? certainties : null;
        var filterRuleIds = ruleIds is { Count: > 0 }
            ? new HashSet<string>(ruleIds, StringComparer.OrdinalIgnoreCase)
            : null;
        var filterExcludeRuleIds = excludeRuleIds is { Count: > 0 }
            ? new HashSet<string>(excludeRuleIds, StringComparer.OrdinalIgnoreCase)
            : null;

        if (filterCertainties is null && filterRuleIds is null && filterExcludeRuleIds is null && !limit.HasValue)
        {
            return this;
        }

        var matched = new List<DoctorDiagnostic>(Diagnostics.Count);
        var matchedRuleCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var errorCount = 0;
        var warningCount = 0;
        var infoCount = 0;
        var confirmedTrapCount = 0;
        var manualCheckCount = 0;
        var apiDiffHandoffCount = 0;
        var hasNumberedMissing = false;

        foreach (var d in Diagnostics)
        {
            if (filterCertainties is not null && !filterCertainties.Contains(d.Certainty))
            {
                continue;
            }

            if (filterRuleIds is not null && !filterRuleIds.Contains(d.RuleId))
            {
                continue;
            }

            if (filterExcludeRuleIds is not null && filterExcludeRuleIds.Contains(d.RuleId))
            {
                continue;
            }

            matched.Add(d);
            matchedRuleCounts[d.RuleId] = matchedRuleCounts.TryGetValue(d.RuleId, out var c) ? c + 1 : 1;
            if (IsNumberedMissingDiagnostic(d))
            {
                hasNumberedMissing = true;
            }

            switch (d.Severity)
            {
                case DiagnosticSeverity.Error:
                    errorCount++;
                    break;
                case DiagnosticSeverity.Warning:
                    warningCount++;
                    break;
                default:
                    infoCount++;
                    break;
            }

            switch (d.Certainty)
            {
                case DiagnosticCertainty.ConfirmedTrap:
                    confirmedTrapCount++;
                    break;
                case DiagnosticCertainty.ManualCheck:
                    manualCheckCount++;
                    break;
                case DiagnosticCertainty.ApiDiffHandoff:
                    apiDiffHandoffCount++;
                    break;
            }
        }

        IReadOnlyList<DoctorDiagnostic> returned;
        if (limit.HasValue)
        {
            returned = limit.Value == 0
                ? []
                : matched
                    .OrderBy(static d => GetCertaintySlicePriority(d.Certainty))
                    .ThenByDescending(static d => d.Severity)
                    .Take(limit.Value)
                    .ToArray();
        }
        else
        {
            returned = matched;
        }

        var totalDiagnostics = matched.Count;
        var omittedDiagnostics = totalDiagnostics - returned.Count;
        var appliedFilter = filterCertainties is not null || filterRuleIds is not null || filterExcludeRuleIds is not null;
        var isFiltered = IsFiltered || appliedFilter;
        var filteredOutDiagnostics = FilteredOutDiagnostics + (Diagnostics.Count - matched.Count);

        return new DoctorReport(
            command: Command,
            scannedAssemblies: ScannedAssemblies,
            capabilities: Capabilities,
            patchResolution: PatchResolution,
            diagnostics: returned,
            schemaVersion: SchemaVersion,
            toolVersion: ToolVersion,
            totalDiagnostics: totalDiagnostics,
            omittedDiagnostics: omittedDiagnostics,
            errorCount: errorCount,
            warningCount: warningCount,
            infoCount: infoCount,
            confirmedTrapCount: confirmedTrapCount,
            manualCheckCount: manualCheckCount,
            apiDiffHandoffCount: apiDiffHandoffCount,
            matchedRuleCounts: matchedRuleCounts,
            upstreamBaseline: UpstreamBaseline,
            isFiltered: isFiltered,
            filteredOutDiagnostics: filteredOutDiagnostics,
            suppressedInSourceCount: SuppressedInSourceCount,
            baselinedDiagnosticsCount: BaselinedDiagnosticsCount,
            spt4EnrichmentActive: Spt4EnrichmentActive,
            hasNumberedMissingMember: hasNumberedMissing,
            freshnessNotices: FreshnessNotices,
            assemblySummary: ComputeMultiAssemblySummary(ScannedAssemblies, matched));
    }

    private static MultiAssemblySummary? ComputeMultiAssemblySummary(
        IReadOnlyList<string> scannedAssemblies,
        IReadOnlyList<DoctorDiagnostic> preLimitDiagnostics)
    {
        var dllPaths = new List<string>();
        var canonicalDllPaths = new List<string>();
        var byCanonicalPath = new Dictionary<string, int>(Analysis.ProjectHealthAnalyzer.FileSystemPathComparer);
        var byAssemblyName = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);

        foreach (var path in scannedAssemblies)
        {
            if (string.IsNullOrWhiteSpace(path) || !path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var canonical = NormalizeAttributionPath(path);
            if (byCanonicalPath.ContainsKey(canonical))
            {
                continue;
            }

            var idx = dllPaths.Count;
            dllPaths.Add(path);
            canonicalDllPaths.Add(canonical);
            byCanonicalPath[canonical] = idx;

            var stem = Path.GetFileNameWithoutExtension(canonical);
            if (!string.IsNullOrWhiteSpace(stem))
            {
                if (!byAssemblyName.TryGetValue(stem, out var indices))
                {
                    indices = [];
                    byAssemblyName[stem] = indices;
                }

                indices.Add(idx);
            }
        }

        if (dllPaths.Count < 2)
        {
            return null;
        }

        var counts = new int[dllPaths.Count];
        foreach (var d in preLimitDiagnostics)
        {
            // Exclude ManualCheck and Info-only notices (e.g. CI_DEGRADED_MODE on assemblyPaths[0])
            if (d.Certainty == DiagnosticCertainty.ManualCheck || d.Severity == DiagnosticSeverity.Info)
            {
                continue;
            }

            var matchedIdx = -1;
            if (!string.IsNullOrWhiteSpace(d.AssemblyPath))
            {
                var canonical = NormalizeAttributionPath(d.AssemblyPath);
                if (byCanonicalPath.TryGetValue(canonical, out var byPathIdx))
                {
                    matchedIdx = byPathIdx;
                }
            }

            if (matchedIdx < 0 && !string.IsNullOrWhiteSpace(d.AssemblyName) &&
                byAssemblyName.TryGetValue(d.AssemblyName, out var byNameIndices) &&
                byNameIndices.Count > 0)
            {
                matchedIdx = byNameIndices[0];
            }

            if (matchedIdx >= 0)
            {
                counts[matchedIdx]++;
            }
        }

        var broken = new List<AssemblyHealthEntry>();
        for (var i = 0; i < dllPaths.Count; i++)
        {
            if (counts[i] > 0)
            {
                var name = Path.GetFileNameWithoutExtension(canonicalDllPaths[i]);
                if (string.IsNullOrWhiteSpace(name))
                {
                    name = Path.GetFileName(canonicalDllPaths[i]);
                }

                broken.Add(new AssemblyHealthEntry(
                    string.IsNullOrWhiteSpace(name) ? ".dll" : name,
                    dllPaths[i],
                    counts[i]));
            }
        }

        broken.Sort(static (a, b) =>
        {
            var countCmp = b.IssueCount.CompareTo(a.IssueCount);
            if (countCmp != 0)
            {
                return countCmp;
            }

            var nameCmp = StringComparer.OrdinalIgnoreCase.Compare(a.AssemblyName, b.AssemblyName);
            return nameCmp != 0
                ? nameCmp
                : StringComparer.OrdinalIgnoreCase.Compare(a.AssemblyPath, b.AssemblyPath);
        });

        return new MultiAssemblySummary(
            TotalAssemblies: dllPaths.Count,
            CleanAssemblies: dllPaths.Count - broken.Count,
            BrokenAssemblies: broken.Count,
            BrokenEntries: broken);
    }

    private static string NormalizeAttributionPath(string path)
    {
        try
        {
            return Path.GetFullPath(path).Replace('\\', '/');
        }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException or NotSupportedException)
        {
            return path.Replace('\\', '/');
        }
    }

    private static bool IsNumberedMissingDiagnostic(DoctorDiagnostic d) =>
        (string.Equals(d.RuleId, RuleIds.MissingTarget, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(d.RuleId, RuleIds.MissingMember, StringComparison.OrdinalIgnoreCase)) &&
        IsNumberedObfuscatedMethodName(d.TargetMember);

    internal static bool IsNumberedObfuscatedMethodName(string? memberName)
    {
        if (string.IsNullOrWhiteSpace(memberName))
        {
            return false;
        }

        ReadOnlySpan<char> span = memberName.AsSpan().Trim();
        int prefixLen;
        if (span.StartsWith("method_", StringComparison.Ordinal))
        {
            prefixLen = 7;
        }
        else if (span.StartsWith("smethod_", StringComparison.Ordinal) ||
                 span.StartsWith("vmethod_", StringComparison.Ordinal) ||
                 span.StartsWith("gmethod_", StringComparison.Ordinal))
        {
            prefixLen = 8;
        }
        else
        {
            return false;
        }

        var tail = span[prefixLen..];
        if (tail.IsEmpty)
        {
            return false;
        }

        foreach (var ch in tail)
        {
            if (!char.IsAsciiDigit(ch))
            {
                return false;
            }
        }

        return true;
    }

    internal static string ResolveCurrentToolVersion(
        string? informationalVersion,
        Version? fallbackAssemblyVersion)
    {
        if (!string.IsNullOrWhiteSpace(informationalVersion))
        {
            var trimmed = informationalVersion.Trim();
            var plusIndex = trimmed.IndexOf('+', StringComparison.Ordinal);
            var semVer = plusIndex >= 0 ? trimmed[..plusIndex].Trim() : trimmed;
            if (!string.IsNullOrWhiteSpace(semVer))
            {
                return semVer;
            }
        }

        return fallbackAssemblyVersion is not null
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"{fallbackAssemblyVersion.Major}.{fallbackAssemblyVersion.Minor}.{Math.Max(0, fallbackAssemblyVersion.Build)}")
            : "0.0.0";
    }

    private static int GetCertaintySlicePriority(DiagnosticCertainty certainty) =>
        certainty switch
        {
            DiagnosticCertainty.ConfirmedTrap => 0,
            DiagnosticCertainty.ApiDiffHandoff => 1,
            _ => 2,
        };
}
