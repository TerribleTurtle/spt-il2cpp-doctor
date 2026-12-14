using SptIl2CppDoctor.Core.Metadata;

namespace SptIl2CppDoctor.Core.Models;

public enum InspectTargetKind
{
    NotFound = 0,
    Type = 1,
    Member = 2,
}

public enum SharedBodyGuardStatus
{
    NotApplicable = 0,
    NotShared = 1,
    Win64SlotGuarded = 2,
    PartiallyCheckable = 3,
    Unguarded = 4,
}

public enum PatchabilityVerdict
{
    Patchable = 0,
    InlinedByCallers = 1,
    SharedNativeBody = 2,
    GenericSharedBody = 3,
    UnpatchableFieldAccessor = 4,
    UnpatchableSyntheticOverload = 5,
    UnpatchableAbstractOrNoBody = 6,
    ManagedWrapperOrUnstripped = 7,
    ReferenceStubUnknown = 8,
}

public enum CallerRelationKind
{
    InlinedCaller = 0,
    ForwardsTo = 1,
}

public enum CallerResolutionStatus
{
    Resolved = 0,
    AmbiguousOverload = 1,
    NativeSubroutine = 2,
    Unresolved = 3,
}

public sealed record InspectedTypeInfo(
    string AssemblyName,
    string AssemblyPath,
    AssemblyOriginTier OriginTier,
    bool IsReferenceAssembly,
    string FullName,
    string MetadataToken,
    string TypeKind,
    bool IsAbstract,
    bool IsSealed,
    int GenericArity,
    string? ObfuscatedName,
    IReadOnlyList<string> BaseChain,
    IReadOnlyList<string> Interfaces,
    bool IsIl2CppObjectBase,
    bool IsNonBlittableValueTypeBox,
    bool IsBlittableClrValueType,
    bool HasCloneMethod,
    int FieldCount,
    int PropertyCount,
    int MethodCount);

public sealed record InspectedInlinedIntoInfo(
    int Count,
    int DirectCalls,
    IReadOnlyList<string> Callers,
    string? ForwardsTo);

public sealed record InspectedNativeBodyInfo(
    string? Rva,
    int SharedRvaCount,
    IReadOnlyList<string> Sharers,
    SharedBodyGuardStatus SharedBodyGuard,
    bool? HasPdataUnwindEntry,
    bool IsPdataInlinedLeaf);

public sealed record InspectedCallerCandidate(
    string AssemblyName,
    string DeclaringType,
    string MethodName,
    string Signature,
    string MetadataToken,
    Il2CppBackingKind BackingKind,
    string? NativeRva,
    int SharedRvaCount,
    SharedBodyGuardStatus SharedBodyGuard,
    int? CallerCount,
    bool IsInlined,
    int InlinedCallerCount,
    int? DirectCalls,
    bool IsPdataInlinedLeaf,
    bool IsSharedNativeBody,
    bool IsGenericSharedBody,
    PatchabilityVerdict Verdict);

public sealed record InspectedCallerResolution(
    string RawDescription,
    CallerRelationKind Relation,
    CallerResolutionStatus Status,
    bool AmbiguousOverload,
    bool IsGlobalEngineOrBcl,
    string? NativeRva,
    IReadOnlyList<InspectedCallerCandidate> Candidates,
    string Notes);

public sealed record InspectedMethodInfo(
    string Name,
    string Signature,
    string MetadataToken,
    string? ObfuscatedName,
    bool IsStatic,
    bool IsVirtual,
    bool IsAbstract,
    bool IsConstructor,
    int GenericArity,
    Il2CppBackingKind BackingKind,
    bool HasNegativeOverloadPriority,
    int? CallerCount,
    InspectedInlinedIntoInfo? InlinedInto,
    InspectedNativeBodyInfo NativeBody,
    bool IsInlined,
    bool IsSharedNativeBody,
    bool IsGenericSharedBody,
    PatchabilityVerdict Verdict,
    IReadOnlyList<string> PatchNotes,
    IReadOnlyList<InspectedCallerResolution> OneHopCallers);

public sealed class InspectReport
{
    public InspectReport(
        string Query,
        bool Found,
        InspectTargetKind TargetKind,
        ScanCapabilities Capabilities,
        InspectedTypeInfo? Type,
        IReadOnlyList<InspectedMethodInfo> Methods,
        string Notes = "",
        int SchemaVersion = SchemaConstants.CurrentSchemaVersion,
        string? ToolVersion = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Query);
        ArgumentNullException.ThrowIfNull(Capabilities);
        ArgumentNullException.ThrowIfNull(Methods);
        ArgumentNullException.ThrowIfNull(Notes);

        this.Query = Query;
        this.Found = Found;
        this.TargetKind = TargetKind;
        this.Capabilities = Capabilities;
        this.Type = Type;
        this.Methods = Methods;
        this.Notes = Notes;
        this.SchemaVersion = SchemaVersion;
        this.ToolVersion = string.IsNullOrWhiteSpace(ToolVersion) ? DoctorReport.CurrentToolVersion : ToolVersion;

        foreach (var method in Methods)
        {
            if (method.Verdict == PatchabilityVerdict.Patchable)
            {
                PatchableCount++;
            }

            if (method.IsInlined)
            {
                InlinedCount++;
            }

            if (method.IsSharedNativeBody)
            {
                SharedNativeBodyCount++;
            }

            if (method.IsGenericSharedBody)
            {
                GenericSharedBodyCount++;
            }

            if (method.Verdict is PatchabilityVerdict.UnpatchableFieldAccessor
                or PatchabilityVerdict.UnpatchableSyntheticOverload
                or PatchabilityVerdict.UnpatchableAbstractOrNoBody)
            {
                UnpatchableCount++;
            }

            OneHopCallerCount += method.OneHopCallers.Count;
            foreach (var caller in method.OneHopCallers)
            {
                if (caller.AmbiguousOverload)
                {
                    AmbiguousCallerCount++;
                }
            }
        }
    }

    public int SchemaVersion { get; }
    public string ToolVersion { get; }
    public string Command { get; } = "inspect";
    public string Query { get; }
    public bool Found { get; }
    public InspectTargetKind TargetKind { get; }
    public ScanCapabilities Capabilities { get; }
    public InspectedTypeInfo? Type { get; }
    public IReadOnlyList<InspectedMethodInfo> Methods { get; }
    public string Notes { get; }

    public int TotalMethods => Methods.Count;
    public int PatchableCount { get; }
    public int InlinedCount { get; }
    public int SharedNativeBodyCount { get; }
    public int GenericSharedBodyCount { get; }
    public int UnpatchableCount { get; }
    public int OneHopCallerCount { get; }
    public int AmbiguousCallerCount { get; }
}
