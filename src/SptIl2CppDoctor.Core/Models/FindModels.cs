using System.Text.Json.Serialization;

namespace SptIl2CppDoctor.Core.Models;

public enum FindMode
{
    TypeSearch = 0,
    RvaLookup = 1,
}

public enum RvaMatchKind
{
    None = 0,
    Exact = 1,
    PdataFunctionStart = 2,
    NativeSubroutine = 3,
    ApproximateFloor = 4,
}

public sealed record FoundTypeMatch(
    string AssemblyName,
    string FullName,
    string? ObfuscatedName,
    string TypeKind,
    string MatchedOn);

public sealed record FoundRvaMethodMatch(
    string AssemblyName,
    string DeclaringType,
    string MethodName,
    string Signature,
    string MetadataToken,
    string Rva,
    bool IsPdataLeaf);

public sealed record FindRvaLookupResult(
    string QueriedRva,
    RvaMatchKind MatchKind,
    string? ResolvedRva,
    long? OffsetFromStart,
    string? PdataBegin,
    string? PdataEnd,
    bool? HasPdataUnwindEntry,
    bool IsPdataLeaf,
    string? NativeSubroutine,
    int SharedRvaCount,
    IReadOnlyList<FoundRvaMethodMatch> Methods);

public sealed class FindReport
{
    public FindReport(
        FindMode Mode,
        string Query,
        bool Found,
        ScanCapabilities Capabilities,
        int TotalMatches,
        int ReturnedMatches,
        int OmittedByLimit,
        IReadOnlyList<FoundTypeMatch>? Types = null,
        FindRvaLookupResult? RvaLookup = null,
        string Notes = "",
        int SchemaVersion = SchemaConstants.CurrentSchemaVersion,
        string? ToolVersion = null,
        UpstreamBaselineDrift? UpstreamBaseline = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Query);
        ArgumentNullException.ThrowIfNull(Capabilities);
        ArgumentNullException.ThrowIfNull(Notes);
        if (TotalMatches < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(TotalMatches), TotalMatches, "TotalMatches must be >= 0.");
        }

        if (ReturnedMatches < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(ReturnedMatches), ReturnedMatches, "ReturnedMatches must be >= 0.");
        }

        if (OmittedByLimit < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(OmittedByLimit), OmittedByLimit, "OmittedByLimit must be >= 0.");
        }

        this.Mode = Mode;
        this.Query = Query;
        this.Found = Found;
        this.Capabilities = Capabilities;
        this.TotalMatches = TotalMatches;
        this.ReturnedMatches = ReturnedMatches;
        this.OmittedByLimit = OmittedByLimit;
        this.Types = Types;
        this.RvaLookup = RvaLookup;
        this.Notes = Notes;
        this.SchemaVersion = SchemaVersion;
        this.ToolVersion = string.IsNullOrWhiteSpace(ToolVersion) ? DoctorReport.CurrentToolVersion : ToolVersion;
        this.UpstreamBaseline = UpstreamBaseline;
    }

    public int SchemaVersion { get; }
    public string ToolVersion { get; }
    public string Command { get; } = "find";
    public FindMode Mode { get; }
    public string Query { get; }
    public bool Found { get; }
    public ScanCapabilities Capabilities { get; }
    public int TotalMatches { get; }
    public int ReturnedMatches { get; }
    public int OmittedByLimit { get; }
    public IReadOnlyList<FoundTypeMatch>? Types { get; }
    public FindRvaLookupResult? RvaLookup { get; }
    public string Notes { get; }
    [JsonIgnore]
    public UpstreamBaselineDrift? UpstreamBaseline { get; }
}
