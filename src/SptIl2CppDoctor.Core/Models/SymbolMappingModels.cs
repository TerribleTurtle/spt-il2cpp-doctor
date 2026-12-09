namespace SptIl2CppDoctor.Core.Models;

public enum SymbolConfidenceBand
{
    Unmatched = 0,
    Ambiguous = 1,
    Medium = 2,
    High = 3,
}

public sealed record SymbolCandidateMatch(
    string TargetAssembly,
    string TargetType,
    string TargetMethod,
    string Signature,
    double Score,
    bool IsPdmLocalFunction,
    string? ObfuscatedNativeName,
    bool IsInlined,
    int? CallerCount);

public sealed record SymbolMappingEntry(
    string QuerySymbol,
    string SourceType,
    string? SourceMethod,
    string? SourceSignature,
    string? LeftNeighborAnchor,
    string? RightNeighborAnchor,
    int SharedAnchorCount,
    SymbolConfidenceBand Confidence,
    SymbolCandidateMatch? BestMatch,
    IReadOnlyList<SymbolCandidateMatch> Candidates,
    string Notes);

public sealed class SymbolMappingReport
{
    public SymbolMappingReport(
        string TargetQuery,
        IReadOnlyList<SymbolMappingEntry> Entries,
        string SchemaVersion = DoctorReport.CurrentSchemaVersion,
        string ToolVersion = DoctorReport.CurrentToolVersion)
    {
        ArgumentNullException.ThrowIfNull(TargetQuery);
        ArgumentNullException.ThrowIfNull(Entries);

        this.TargetQuery = TargetQuery;
        this.Entries = Entries;
        this.SchemaVersion = SchemaVersion;
        this.ToolVersion = ToolVersion;

        foreach (var entry in Entries)
        {
            switch (entry.Confidence)
            {
                case SymbolConfidenceBand.High:
                    HighCount++;
                    break;
                case SymbolConfidenceBand.Medium:
                    MediumCount++;
                    break;
                case SymbolConfidenceBand.Ambiguous:
                    AmbiguousCount++;
                    break;
                default:
                    UnmatchedCount++;
                    break;
            }
        }
    }

    public string SchemaVersion { get; }
    public string ToolVersion { get; }
    public string Command { get; } = "map-symbols";
    public string TargetQuery { get; }
    public IReadOnlyList<SymbolMappingEntry> Entries { get; }

    public int TotalEntries => Entries.Count;
    public int HighCount { get; }
    public int MediumCount { get; }
    public int AmbiguousCount { get; }
    public int UnmatchedCount { get; }
}
