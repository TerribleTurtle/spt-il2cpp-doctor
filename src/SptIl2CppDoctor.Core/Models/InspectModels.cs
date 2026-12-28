using System.Text.Json.Serialization;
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
    PatchabilityVerdict Verdict,
    IReadOnlyList<InspectedCallerResolution>? Callers = null);

public sealed record InspectedCallerResolution(
    string RawDescription,
    CallerRelationKind Relation,
    CallerResolutionStatus Status,
    bool AmbiguousOverload,
    bool IsGlobalEngineOrBcl,
    string? NativeRva,
    IReadOnlyList<InspectedCallerCandidate> Candidates,
    string Notes);

public sealed record InspectedPropertyInfo(
    string Name,
    string Type,
    bool HasGetter,
    bool HasSetter,
    bool IsStatic,
    Il2CppBackingKind BackingKind);

public sealed record InspectedFieldInfo(
    string Name,
    string Type,
    bool IsStatic,
    bool IsLiteral,
    bool IsInitOnly,
    bool IsPublic);

public sealed record InspectedNestedTypeInfo(
    string FullName,
    string Name,
    string TypeKind,
    bool IsPublic,
    string? ObfuscatedName,
    int MethodCount);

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
    IReadOnlyList<InspectedCallerResolution> OneHopCallers,
    [property: JsonIgnore] int? OverloadResolutionPriority = null);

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
        string? ToolVersion = null,
        UpstreamBaselineDrift? UpstreamBaseline = null,
        IReadOnlyList<InspectedPropertyInfo>? Properties = null,
        IReadOnlyList<InspectedFieldInfo>? Fields = null,
        IReadOnlyList<InspectedNestedTypeInfo>? NestedTypes = null)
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
        this.Properties = Properties;
        this.Fields = Fields;
        this.NestedTypes = NestedTypes;
        this.Notes = Notes;
        this.SchemaVersion = SchemaVersion;
        this.ToolVersion = string.IsNullOrWhiteSpace(ToolVersion) ? DoctorReport.CurrentToolVersion : ToolVersion;
        this.UpstreamBaseline = UpstreamBaseline;
        TotalMethods = Methods.Count;
        OmittedFieldAccessors = 0;
        OmittedByFilter = 0;
        OmittedByLimit = 0;

        foreach (var method in Methods)
        {
            switch (method.Verdict)
            {
                case PatchabilityVerdict.Patchable:
                    PatchableCount++;
                    break;
                case PatchabilityVerdict.SharedNativeBody:
                    ExclusiveSharedRvaCount++;
                    break;
                case PatchabilityVerdict.GenericSharedBody:
                    ExclusiveGenericSharedCount++;
                    break;
                case PatchabilityVerdict.UnpatchableFieldAccessor:
                case PatchabilityVerdict.UnpatchableSyntheticOverload:
                case PatchabilityVerdict.UnpatchableAbstractOrNoBody:
                    UnpatchableCount++;
                    break;
                case PatchabilityVerdict.ManagedWrapperOrUnstripped:
                    ManagedWrapperCount++;
                    break;
                case PatchabilityVerdict.ReferenceStubUnknown:
                    ReferenceStubUnknownCount++;
                    break;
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

    private InspectReport(
        string query,
        bool found,
        InspectTargetKind targetKind,
        ScanCapabilities capabilities,
        InspectedTypeInfo? type,
        IReadOnlyList<InspectedMethodInfo> methods,
        string notes,
        int schemaVersion,
        string toolVersion,
        int totalMethods,
        int omittedFieldAccessors,
        int omittedByFilter,
        int omittedByLimit,
        int patchableCount,
        int inlinedCount,
        int sharedNativeBodyCount,
        int genericSharedBodyCount,
        int unpatchableCount,
        int exclusiveSharedRvaCount,
        int exclusiveGenericSharedCount,
        int managedWrapperCount,
        int referenceStubUnknownCount,
        int oneHopCallerCount,
        int ambiguousCallerCount,
        UpstreamBaselineDrift? upstreamBaseline,
        IReadOnlyList<InspectedPropertyInfo>? properties,
        IReadOnlyList<InspectedFieldInfo>? fields,
        IReadOnlyList<InspectedNestedTypeInfo>? nestedTypes)
    {
        Query = query;
        Found = found;
        TargetKind = targetKind;
        Capabilities = capabilities;
        Type = type;
        Methods = methods;
        Properties = properties;
        Fields = fields;
        NestedTypes = nestedTypes;
        Notes = notes;
        SchemaVersion = schemaVersion;
        ToolVersion = toolVersion;
        TotalMethods = totalMethods;
        OmittedFieldAccessors = omittedFieldAccessors;
        OmittedByFilter = omittedByFilter;
        OmittedByLimit = omittedByLimit;
        PatchableCount = patchableCount;
        InlinedCount = inlinedCount;
        SharedNativeBodyCount = sharedNativeBodyCount;
        GenericSharedBodyCount = genericSharedBodyCount;
        UnpatchableCount = unpatchableCount;
        ExclusiveSharedRvaCount = exclusiveSharedRvaCount;
        ExclusiveGenericSharedCount = exclusiveGenericSharedCount;
        ManagedWrapperCount = managedWrapperCount;
        ReferenceStubUnknownCount = referenceStubUnknownCount;
        OneHopCallerCount = oneHopCallerCount;
        AmbiguousCallerCount = ambiguousCallerCount;
        UpstreamBaseline = upstreamBaseline;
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
    public IReadOnlyList<InspectedPropertyInfo>? Properties { get; }
    public IReadOnlyList<InspectedFieldInfo>? Fields { get; }
    public IReadOnlyList<InspectedNestedTypeInfo>? NestedTypes { get; }
    public string Notes { get; }
    [JsonIgnore]
    public UpstreamBaselineDrift? UpstreamBaseline { get; }

    public int TotalMethods { get; }
    public int ReturnedMethods => Methods.Count;
    public int OmittedFieldAccessors { get; }
    public int OmittedByFilter { get; }
    public int OmittedByLimit { get; }
    public int PatchableCount { get; }
    public int InlinedCount { get; }
    public int SharedNativeBodyCount { get; }
    public int GenericSharedBodyCount { get; }
    public int UnpatchableCount { get; }
    [JsonIgnore]
    public int ExclusiveSharedRvaCount { get; }
    [JsonIgnore]
    public int ExclusiveGenericSharedCount { get; }
    [JsonIgnore]
    public int ManagedWrapperCount { get; }
    [JsonIgnore]
    public int ReferenceStubUnknownCount { get; }
    public int OneHopCallerCount { get; }
    public int AmbiguousCallerCount { get; }

    public InspectReport Slice(
        bool includeFieldAccessors = true,
        int? limit = null,
        string? filter = null,
        bool patchableOnly = false)
    {
        if (limit is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), limit, "Limit must be >= 0.");
        }

        IReadOnlyList<InspectedMethodInfo> afterFieldFilter = !includeFieldAccessors && TargetKind == InspectTargetKind.Type
            ? Methods.Where(static m => m.Verdict != PatchabilityVerdict.UnpatchableFieldAccessor).ToArray()
            : Methods;
        var newlyOmittedFields = Methods.Count - afterFieldFilter.Count;

        var trimmedFilter = string.IsNullOrWhiteSpace(filter) ? null : filter.Trim();
        IEnumerable<InspectedMethodInfo> filteredSeq = afterFieldFilter;
        if (trimmedFilter is not null)
        {
            filteredSeq = filteredSeq.Where(m =>
                m.Name.Contains(trimmedFilter, StringComparison.OrdinalIgnoreCase) ||
                m.Signature.Contains(trimmedFilter, StringComparison.OrdinalIgnoreCase) ||
                (m.ObfuscatedName is not null && m.ObfuscatedName.Contains(trimmedFilter, StringComparison.OrdinalIgnoreCase)));
        }

        if (patchableOnly)
        {
            filteredSeq = filteredSeq.Where(static m => m.Verdict == PatchabilityVerdict.Patchable);
        }

        IReadOnlyList<InspectedMethodInfo> afterFilter = trimmedFilter is not null || patchableOnly
            ? filteredSeq.ToArray()
            : afterFieldFilter;
        var newlyOmittedFilter = afterFieldFilter.Count - afterFilter.Count;

        IReadOnlyList<InspectedMethodInfo> finalMethods = limit.HasValue && afterFilter.Count > limit.Value
            ? afterFilter.Take(limit.Value).ToArray()
            : afterFilter;
        var newlyOmittedLimit = afterFilter.Count - finalMethods.Count;

        if (newlyOmittedFields == 0 && newlyOmittedFilter == 0 && newlyOmittedLimit == 0)
        {
            return this;
        }

        return new InspectReport(
            query: Query,
            found: Found,
            targetKind: TargetKind,
            capabilities: Capabilities,
            type: Type,
            methods: finalMethods,
            notes: Notes,
            schemaVersion: SchemaVersion,
            toolVersion: ToolVersion,
            totalMethods: TotalMethods,
            omittedFieldAccessors: OmittedFieldAccessors + newlyOmittedFields,
            omittedByFilter: OmittedByFilter + newlyOmittedFilter,
            omittedByLimit: OmittedByLimit + newlyOmittedLimit,
            patchableCount: PatchableCount,
            inlinedCount: InlinedCount,
            sharedNativeBodyCount: SharedNativeBodyCount,
            genericSharedBodyCount: GenericSharedBodyCount,
            unpatchableCount: UnpatchableCount,
            exclusiveSharedRvaCount: ExclusiveSharedRvaCount,
            exclusiveGenericSharedCount: ExclusiveGenericSharedCount,
            managedWrapperCount: ManagedWrapperCount,
            referenceStubUnknownCount: ReferenceStubUnknownCount,
            oneHopCallerCount: OneHopCallerCount,
            ambiguousCallerCount: AmbiguousCallerCount,
            upstreamBaseline: UpstreamBaseline,
            properties: Properties,
            fields: Fields,
            nestedTypes: NestedTypes);
    }

    internal InspectReport WithExpandedCallers(
        IReadOnlyList<InspectedMethodInfo> expandedMethods,
        string? additionalNote = null)
    {
        var combinedNotes = string.IsNullOrWhiteSpace(additionalNote)
            ? Notes
            : string.IsNullOrWhiteSpace(Notes)
                ? additionalNote
                : $"{Notes} {additionalNote}";

        return new InspectReport(
            query: Query,
            found: Found,
            targetKind: TargetKind,
            capabilities: Capabilities,
            type: Type,
            methods: expandedMethods,
            notes: combinedNotes,
            schemaVersion: SchemaVersion,
            toolVersion: ToolVersion,
            totalMethods: TotalMethods,
            omittedFieldAccessors: OmittedFieldAccessors,
            omittedByFilter: OmittedByFilter,
            omittedByLimit: OmittedByLimit,
            patchableCount: PatchableCount,
            inlinedCount: InlinedCount,
            sharedNativeBodyCount: SharedNativeBodyCount,
            genericSharedBodyCount: GenericSharedBodyCount,
            unpatchableCount: UnpatchableCount,
            exclusiveSharedRvaCount: ExclusiveSharedRvaCount,
            exclusiveGenericSharedCount: ExclusiveGenericSharedCount,
            managedWrapperCount: ManagedWrapperCount,
            referenceStubUnknownCount: ReferenceStubUnknownCount,
            oneHopCallerCount: OneHopCallerCount,
            ambiguousCallerCount: AmbiguousCallerCount,
            upstreamBaseline: UpstreamBaseline,
            properties: Properties,
            fields: Fields,
            nestedTypes: NestedTypes);
    }
}
