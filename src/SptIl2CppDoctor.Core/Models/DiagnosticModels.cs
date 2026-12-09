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
}

public enum FailOnThreshold
{
    None = 0,
    Error = 1,
    Warn = 2,
}

public sealed record RuleDescriptor(
    string Id,
    string ShortDescription,
    DiagnosticSeverity DefaultSeverity,
    DiagnosticCertainty DefaultCertainty);

public sealed record DoctorDiagnostic(
    string RuleId,
    DiagnosticSeverity Severity,
    DiagnosticCertainty Certainty,
    string Message,
    string? RecommendedFix,
    string AssemblyName,
    string AssemblyPath,
    string? SourceType,
    string? SourceMember,
    string? TargetAssembly,
    string? TargetType,
    string? TargetMember);

public sealed record ScanCapabilities(
    bool InteropAssembliesLoaded,
    bool ReferenceStubsOnly,
    bool MethodAddressDbLoaded,
    bool PdataLoaded);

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

public sealed class DoctorReport
{
    public const string CurrentSchemaVersion = "1.0";
    public const string CurrentToolVersion = "0.1.0";

    public DoctorReport(
        string Command,
        IReadOnlyList<string> ScannedAssemblies,
        ScanCapabilities Capabilities,
        PatchResolutionSummary? PatchResolution,
        IReadOnlyList<DoctorDiagnostic> Diagnostics,
        string SchemaVersion = CurrentSchemaVersion,
        string ToolVersion = CurrentToolVersion)
    {
        ArgumentNullException.ThrowIfNull(Command);
        ArgumentNullException.ThrowIfNull(ScannedAssemblies);
        ArgumentNullException.ThrowIfNull(Capabilities);
        ArgumentNullException.ThrowIfNull(Diagnostics);

        this.Command = Command;
        this.ScannedAssemblies = ScannedAssemblies;
        this.Capabilities = Capabilities;
        this.PatchResolution = PatchResolution;
        this.Diagnostics = Diagnostics;
        this.SchemaVersion = SchemaVersion;
        this.ToolVersion = ToolVersion;

        foreach (var d in Diagnostics)
        {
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
    }

    public string SchemaVersion { get; }
    public string ToolVersion { get; }
    public string Command { get; }
    public IReadOnlyList<string> ScannedAssemblies { get; }
    public ScanCapabilities Capabilities { get; }
    public PatchResolutionSummary? PatchResolution { get; }
    public IReadOnlyList<DoctorDiagnostic> Diagnostics { get; }

    public int TotalDiagnostics => Diagnostics.Count;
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
}
